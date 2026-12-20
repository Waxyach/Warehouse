using System.Globalization;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;

namespace Warehouse.Core.Services;

public sealed class ExportService(
    IStockService stockService,
    IRepairOrderService repairOrderService,
    IAnalyticsService analyticsService,
    TimeProvider timeProvider) : IExportService
{
    private const string FontFamily = "Segoe UI";
    private const string MonochromeHeaderBg = "#EDEDED";
    private const float GridBorderWidth = 0.75f;
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    static ExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = true;
    }

    #region Звіти по складу

    public async Task<Result<byte[]>> ExportStockPdfAsync(
        StockFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        var groups = await stockService.GetCatalogAsync(filter, cancellationToken);
        var generatedAt = timeProvider.GetLocalNow().DateTime;
        var totalMaterials = groups.Sum(g => g.Materials.Count);

        var nonEmptyGroups = groups.Where(g => g.Materials.Count > 0).ToList();
        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                ConfigurePage(page);

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("Відомість складських залишків")
                        .FontSize(14).Bold().FontColor(Colors.Black);

                    var subtitle = $"Станом на {generatedAt:dd.MM.yyyy HH:mm}";
                    if (!string.IsNullOrWhiteSpace(filter?.SearchText))
                    {
                        subtitle += $"  |  Фільтр: «{filter.SearchText.Trim()}»";
                    }

                    col.Item().PaddingTop(2).AlignCenter().Text(subtitle)
                        .FontSize(9).FontColor(Colors.Black);
                    col.Item().PaddingTop(6);
                });

                page.Content().Column(col =>
                {
                    if (totalMaterials == 0)
                    {
                        col.Item().PaddingVertical(20).AlignCenter()
                            .Text("За заданими критеріями матеріали на складі відсутні.")
                            .FontSize(9.5f).FontColor(Colors.Black);
                        return;
                    }

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(34);
                            columns.RelativeColumn();
                            columns.ConstantColumn(68);
                            columns.ConstantColumn(86);
                        });

                        table.Header(header =>
                        {
                            ExcelHeaderCell(header.Cell(), "№", alignCenter: true);
                            ExcelHeaderCell(header.Cell(), "Назва");
                            ExcelHeaderCell(header.Cell(), "Од. вим.", alignCenter: true);
                            ExcelHeaderCell(header.Cell(), "Залишок", alignRight: true);
                        });

                        foreach (var group in nonEmptyGroups)
                        {
                            table.Cell().ColumnSpan(4)
                                .Background(MonochromeHeaderBg)
                                .Border(GridBorderWidth).BorderColor(Colors.Black)
                                .PaddingVertical(3.5f).PaddingHorizontal(5)
                                .Text(group.CategoryName.ToUpper(UkCulture))
                                .FontSize(9.5f).Bold().FontColor(Colors.Black);

                            var index = 1;
                            foreach (var mat in group.Materials)
                            {
                                ExcelBodyCell(table.Cell(), index.ToString(UkCulture), alignCenter: true);
                                ExcelBodyCell(table.Cell(), mat.Name);
                                ExcelBodyCell(table.Cell(), mat.UnitShortName, alignCenter: true);
                                ExcelBodyCell(table.Cell(), FormatQuantity(mat.Quantity, mat.UnitDecimalPlaces), alignRight: true);
                                index++;
                            }
                        }
                    });

                    col.Item().PaddingTop(8)
                        .Text($"Всього категорій: {nonEmptyGroups.Count}   |   Всього позицій: {totalMaterials}")
                        .FontSize(9).Bold().FontColor(Colors.Black);
                });

                ConfigureFooter(page);
            });
        }).GeneratePdf();

        return Result<byte[]>.Ok(bytes);
    }

    public async Task<Result> ExportStockPdfAsync(
        string filePath,
        StockFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportStockPdfAsync(filter, cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    public async Task<Result<byte[]>> ExportStockExcelAsync(
        StockFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        var groups = await stockService.GetCatalogAsync(filter, cancellationToken);
        var generatedAt = timeProvider.GetLocalNow().DateTime;

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Залишки на складі");

        ws.Cell(1, 1).Value = "Відомість залишків матеріалів на складі";
        ws.Range(1, 1, 1, 4).Merge().Style.Font.SetBold().Font.SetFontSize(14);

        ws.Cell(2, 1).Value = $"Станом на: {generatedAt:dd.MM.yyyy HH:mm}";
        ws.Range(2, 1, 2, 4).Merge().Style.Font.SetItalic().Font.SetFontColor(XLColor.DimGray);

        var row = 4;
        ws.Cell(row, 1).Value = "№";
        ws.Cell(row, 2).Value = "Найменування матеріалу";
        ws.Cell(row, 3).Value = "Од. виміру";
        ws.Cell(row, 4).Value = "Залишок";
        StyleExcelHeaderRow(ws.Range(row, 1, row, 4));
        row++;

        var totalCount = 0;
        foreach (var group in groups.Where(g => g.Materials.Count > 0))
        {
            ws.Cell(row, 1).Value = $"{group.CategoryName} ({group.Materials.Count})";
            var catRange = ws.Range(row, 1, row, 4).Merge();
            catRange.Style.Font.SetBold();
            catRange.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#EEF2F7"));
            catRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            row++;

            var idx = 1;
            foreach (var mat in group.Materials)
            {
                ws.Cell(row, 1).Value = idx++;
                ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Cell(row, 2).Value = mat.Name;
                ws.Cell(row, 3).Value = mat.UnitShortName;
                ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 4).Value = mat.Quantity;
                ws.Cell(row, 4).Style.NumberFormat.Format = BuildExcelNumberFormat(mat.UnitDecimalPlaces);
                ws.Range(row, 1, row, 4).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                ws.Range(row, 1, row, 4).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                row++;
                totalCount++;
            }
        }

        row++;
        ws.Cell(row, 1).Value = $"Усього позицій: {totalCount}";
        ws.Range(row, 1, row, 4).Merge().Style.Font.SetBold();

        ws.Column(1).Width = 8;
        ws.Column(2).Width = 46;
        ws.Column(3).Width = 14;
        ws.Column(4).Width = 16;

        return Result<byte[]>.Ok(SaveWorkbookToBytes(workbook));
    }

    public async Task<Result> ExportStockExcelAsync(
        string filePath,
        StockFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportStockExcelAsync(filter, cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    #endregion

    #region Звіти по ремонтних відомостях

    public async Task<Result<byte[]>> ExportRepairOrderPdfAsync(
        int repairOrderId,
        CancellationToken cancellationToken = default)
    {
        var order = await repairOrderService.GetOrderByIdAsync(repairOrderId, cancellationToken);
        if (order is null)
        {
            return Result<byte[]>.Fail(Error.NotFound($"Ремонтну відомість (ID={repairOrderId}) не знайдено."));
        }

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                ConfigurePage(page);

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text($"Ремонтна відомість № {order.OrderNumber}")
                        .FontSize(15).Bold().FontColor(Colors.Black);

                    var datesLine = $"Дата створення: {order.CreatedAt:dd.MM.yyyy HH:mm}";
                    if (order.ClosedAt.HasValue)
                    {
                        datesLine += $"   |   Дата видачі (закриття): {order.ClosedAt.Value:dd.MM.yyyy HH:mm}";
                    }

                    col.Item().PaddingTop(3).AlignRight().Text(datesLine)
                        .FontSize(9).FontColor(Colors.Black);
                    col.Item().PaddingTop(6);
                });

                page.Content().Column(col =>
                {
                    col.Item().Table(meta =>
                    {
                        meta.ColumnsDefinition(c =>
                        {
                            c.ConstantColumn(110);
                            c.RelativeColumn();
                        });

                        ExcelMetaRow(meta, "Техніка:", order.EquipmentName ?? "—");
                        ExcelMetaRow(meta, "Відповідальний:", order.AssigneeName ?? "—");
                        if (!string.IsNullOrWhiteSpace(order.Description))
                        {
                            ExcelMetaRow(meta, "Нотатка:", order.Description);
                        }
                    });

                    col.Item().PaddingTop(10).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(34);
                            columns.RelativeColumn();
                            columns.ConstantColumn(70);
                            columns.ConstantColumn(88);
                        });

                        table.Header(header =>
                        {
                            ExcelHeaderCell(header.Cell(), "№", alignCenter: true);
                            ExcelHeaderCell(header.Cell(), "Назва");
                            ExcelHeaderCell(header.Cell(), "Од. вим.", alignCenter: true);
                            ExcelHeaderCell(header.Cell(), "Кількість", alignRight: true);
                        });

                        var index = 1;
                        foreach (var item in order.Items)
                        {
                            ExcelBodyCell(table.Cell(), index.ToString(UkCulture), alignCenter: true);
                            ExcelBodyCell(table.Cell(), item.MaterialName);
                            ExcelBodyCell(table.Cell(), item.UnitShortName, alignCenter: true);
                            ExcelBodyCell(table.Cell(), FormatQuantity(item.Quantity, item.UnitDecimalPlaces), alignRight: true);
                            index++;
                        }

                        table.Cell().ColumnSpan(4)
                            .Background(MonochromeHeaderBg)
                            .Border(GridBorderWidth).BorderColor(Colors.Black)
                            .PaddingVertical(3.5f).PaddingHorizontal(5)
                            .AlignRight()
                            .Text($"Всього позицій: {order.Items.Count}")
                            .FontSize(9).Bold().FontColor(Colors.Black);
                    });
                });

                ConfigureFooter(page);
            });
        }).GeneratePdf();

        return Result<byte[]>.Ok(bytes);
    }

    public async Task<Result> ExportRepairOrderPdfAsync(
        int repairOrderId,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportRepairOrderPdfAsync(repairOrderId, cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    public async Task<Result<byte[]>> ExportRepairOrderExcelAsync(
        int repairOrderId,
        CancellationToken cancellationToken = default)
    {
        var order = await repairOrderService.GetOrderByIdAsync(repairOrderId, cancellationToken);
        if (order is null)
        {
            return Result<byte[]>.Fail(Error.NotFound($"Ремонтну відомість (ID={repairOrderId}) не знайдено."));
        }

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Ремонтна відомість");

        ws.Cell(1, 1).Value = $"Ремонтна відомість № {order.OrderNumber}";
        ws.Range(1, 1, 1, 5).Merge().Style.Font.SetBold().Font.SetFontSize(14);

        ws.Cell(3, 1).Value = "Статус:";
        ws.Cell(3, 2).Value = order.StatusLabel;
        ws.Cell(4, 1).Value = "Дата створення:";
        ws.Cell(4, 2).Value = order.CreatedAt.ToString("dd.MM.yyyy HH:mm", UkCulture);
        ws.Cell(5, 1).Value = "Дата закриття:";
        ws.Cell(5, 2).Value = order.ClosedAt?.ToString("dd.MM.yyyy HH:mm", UkCulture) ?? "—";
        ws.Cell(6, 1).Value = "Відповідальний:";
        ws.Cell(6, 2).Value = order.AssigneeName ?? "—";
        ws.Cell(7, 1).Value = "Техніка / об'єкт:";
        ws.Cell(7, 2).Value = order.EquipmentName ?? "—";
        ws.Cell(8, 1).Value = "Опис робіт:";
        ws.Cell(8, 2).Value = order.Description ?? "—";
        ws.Range(3, 1, 8, 1).Style.Font.SetBold();

        var row = 10;
        ws.Cell(row, 1).Value = "№";
        ws.Cell(row, 2).Value = "Матеріал";
        ws.Cell(row, 3).Value = "Категорія";
        ws.Cell(row, 4).Value = "Од. виміру";
        ws.Cell(row, 5).Value = "Кількість";
        StyleExcelHeaderRow(ws.Range(row, 1, row, 5));
        row++;

        var idx = 1;
        foreach (var item in order.Items)
        {
            ws.Cell(row, 1).Value = idx++;
            ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Cell(row, 2).Value = item.MaterialName;
            ws.Cell(row, 3).Value = item.CategoryName;
            ws.Cell(row, 4).Value = item.UnitShortName;
            ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 5).Value = item.Quantity;
            ws.Cell(row, 5).Style.NumberFormat.Format = BuildExcelNumberFormat(item.UnitDecimalPlaces);
            ws.Range(row, 1, row, 5).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            ws.Range(row, 1, row, 5).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            row++;
        }

        row += 2;
        ws.Cell(row, 1).Value = "Видав (комірник): _______________________ / _______________________ /";
        ws.Range(row, 1, row, 5).Merge();
        row += 2;
        ws.Cell(row, 1).Value = "Отримав (відповідальний): _______________________ / _______________________ /";
        ws.Range(row, 1, row, 5).Merge();

        ws.Column(1).Width = 20;
        ws.Column(2).Width = 42;
        ws.Column(3).Width = 28;
        ws.Column(4).Width = 14;
        ws.Column(5).Width = 14;

        return Result<byte[]>.Ok(SaveWorkbookToBytes(workbook));
    }

    public async Task<Result> ExportRepairOrderExcelAsync(
        int repairOrderId,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportRepairOrderExcelAsync(repairOrderId, cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    #endregion

    #region Аналітичні звіти

    public Task<Result<byte[]>> ExportAnalyticsPdfAsync(
        DateTime periodStart,
        DateTime periodEnd,
        CancellationToken cancellationToken = default) =>
        ExportAnalyticsPdfAsync(periodStart, periodEnd, new AnalyticsPdfExportOptions(), cancellationToken);

    public async Task<Result<byte[]>> ExportAnalyticsPdfAsync(
        DateTime periodStart,
        DateTime periodEnd,
        AnalyticsPdfExportOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!options.IncludeMaterialsTable && !options.IncludeCategorySummary && !options.IncludeDimensionBreakdown)
        {
            return Result<byte[]>.Fail(Error.Validation("Оберіть хоча б один розділ для експорту у PDF."));
        }

        var analyticsResult = await analyticsService.GetConsumptionAnalyticsAsync(periodStart, periodEnd, cancellationToken);
        if (analyticsResult.IsFailure)
        {
            return Result<byte[]>.Fail(analyticsResult.Error!);
        }

        var data = analyticsResult.Value;
        var summary = data.Summary;
        var compare = options.CompareWithPrevious;
        var categoryId = options.CategoryId;

        var filteredMaterials = data.Materials
            .Where(m => !categoryId.HasValue || m.CategoryId == categoryId.Value)
            .Where(m => compare || m.CurrentQuantity > 0m)
            .ToList();

        var filteredCategories = data.ByCategory
            .Where(c => !categoryId.HasValue || c.CategoryId == categoryId.Value)
            .Select(c => c with
            {
                Materials = c.Materials.Where(m => compare || m.CurrentQuantity > 0m).ToList()
            })
            .Where(c => c.Materials.Count > 0)
            .ToList();

        var categoryFilterName = categoryId.HasValue
            ? filteredCategories.FirstOrDefault()?.CategoryName
              ?? data.ByCategory.FirstOrDefault(c => c.CategoryId == categoryId.Value)?.CategoryName
            : null;

        var bytes = Document.Create(container =>
        {
            container.Page(page =>
            {
                ConfigurePage(page);

                page.Header().Column(col =>
                {
                    col.Item().AlignCenter().Text("Аналітичний звіт витрат матеріалів")
                        .FontSize(14).Bold().FontColor(Colors.Black);

                    var periodSubtitle = compare
                        ? $"Поточний період: {summary.CurrentPeriodStart:dd.MM.yyyy} – {summary.CurrentPeriodEnd:dd.MM.yyyy}   |   " +
                          $"Попередній період: {summary.PreviousPeriodStart:dd.MM.yyyy} – {summary.PreviousPeriodEnd:dd.MM.yyyy}"
                        : $"Період: {summary.CurrentPeriodStart:dd.MM.yyyy} – {summary.CurrentPeriodEnd:dd.MM.yyyy} (без порівняння)";

                    if (!string.IsNullOrWhiteSpace(categoryFilterName))
                    {
                        periodSubtitle += $"   |   Категорія: {categoryFilterName}";
                    }

                    col.Item().PaddingTop(2).AlignCenter().Text(periodSubtitle)
                        .FontSize(8.5f).FontColor(Colors.Black);
                    col.Item().PaddingTop(6);
                });

                page.Content().Column(col =>
                {
                    // Монохромна зведена таблиця без кольорових карток.
                    col.Item().Table(kpi =>
                    {
                        kpi.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(2.4f);
                            c.ConstantColumn(95);
                            if (compare)
                            {
                                c.ConstantColumn(95);
                                c.ConstantColumn(95);
                            }
                        });

                        ExcelHeaderCell(kpi.Cell(), "Показник");
                        ExcelHeaderCell(kpi.Cell(), "Поточний період", alignRight: true);
                        if (compare)
                        {
                            ExcelHeaderCell(kpi.Cell(), "Попередній період", alignRight: true);
                            ExcelHeaderCell(kpi.Cell(), "Зміна", alignRight: true);
                        }

                        ExcelBodyCell(kpi.Cell(), "Проведено відомостей");
                        ExcelBodyCell(kpi.Cell(), summary.CurrentOrderCount.ToString(UkCulture), alignRight: true);
                        if (compare)
                        {
                            ExcelBodyCell(kpi.Cell(), summary.PreviousOrderCount.ToString(UkCulture), alignRight: true);
                            ExcelBodyCell(kpi.Cell(), $"{summary.OrderCountDelta:+#;-#;0} ({FormatPercent(summary.OrderCountPercentChange)})", alignRight: true);
                        }

                        ExcelBodyCell(kpi.Cell(), "Списано найменувань");
                        ExcelBodyCell(kpi.Cell(), summary.UniqueMaterialsUsedCount.ToString(UkCulture), alignRight: true);
                        if (compare)
                        {
                            ExcelBodyCell(kpi.Cell(), summary.PreviousUniqueMaterialsUsedCount.ToString(UkCulture), alignRight: true);
                            ExcelBodyCell(kpi.Cell(), (summary.UniqueMaterialsUsedCount - summary.PreviousUniqueMaterialsUsedCount).ToString("+#;-#;0", UkCulture), alignRight: true);
                        }

                        ExcelBodyCell(kpi.Cell(), "Задіяно одиниць техніки");
                        ExcelBodyCell(kpi.Cell(), summary.EquipmentInvolvedCount.ToString(UkCulture), alignRight: true);
                        if (compare)
                        {
                            ExcelBodyCell(kpi.Cell(), summary.PreviousEquipmentInvolvedCount.ToString(UkCulture), alignRight: true);
                            ExcelBodyCell(kpi.Cell(), (summary.EquipmentInvolvedCount - summary.PreviousEquipmentInvolvedCount).ToString("+#;-#;0", UkCulture), alignRight: true);
                        }
                    });

                    if (options.IncludeMaterialsTable)
                    {
                        col.Item().PaddingTop(12).Text("Витрати за матеріалами").FontSize(10.5f).Bold().FontColor(Colors.Black);
                        if (filteredMaterials.Count == 0)
                        {
                            col.Item().PaddingTop(4).Text("За обраними фільтрами витрат матеріалів не знайдено.")
                                .FontSize(9).FontColor(Colors.Black);
                        }
                        else
                        {
                            col.Item().PaddingTop(4).Element(c => RenderAnalyticsMaterialTableBw(c, filteredMaterials, compare));
                        }
                    }

                    if (options.IncludeCategorySummary)
                    {
                        col.Item().PaddingTop(12).Text("Зведення за категоріями").FontSize(10.5f).Bold().FontColor(Colors.Black);
                        if (filteredCategories.Count == 0)
                        {
                            col.Item().PaddingTop(4).Text("Дані за категоріями відсутні.").FontSize(9).FontColor(Colors.Black);
                        }
                        else
                        {
                            col.Item().PaddingTop(4).Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.ConstantColumn(30);
                                    c.RelativeColumn();
                                    c.ConstantColumn(105);
                                    if (compare)
                                    {
                                        c.ConstantColumn(105);
                                    }
                                });

                                table.Header(h =>
                                {
                                    ExcelHeaderCell(h.Cell(), "№", alignCenter: true);
                                    ExcelHeaderCell(h.Cell(), "Категорія");
                                    ExcelHeaderCell(h.Cell(), "Позицій (поточний)", alignRight: true);
                                    if (compare)
                                    {
                                        ExcelHeaderCell(h.Cell(), "Позицій (попередній)", alignRight: true);
                                    }
                                });

                                var idx = 1;
                                foreach (var cat in filteredCategories)
                                {
                                    var curCount = cat.Materials.Count(m => m.CurrentQuantity > 0m);
                                    var prevCount = cat.Materials.Count(m => m.PreviousQuantity > 0m);
                                    ExcelBodyCell(table.Cell(), idx.ToString(UkCulture), alignCenter: true);
                                    ExcelBodyCell(table.Cell(), cat.CategoryName);
                                    ExcelBodyCell(table.Cell(), curCount.ToString(UkCulture), alignRight: true);
                                    if (compare)
                                    {
                                        ExcelBodyCell(table.Cell(), prevCount.ToString(UkCulture), alignRight: true);
                                    }

                                    idx++;
                                }
                            });
                        }
                    }

                    if (options.IncludeDimensionBreakdown)
                    {
                        (string sectionTitle, List<(string Title, IReadOnlyList<MaterialConsumptionRowDto> Rows)> groups) = options.ActiveDimension switch
                        {
                            AnalyticsExportDimension.Category => (
                                "Деталізація розрізу: За категоріями",
                                filteredCategories.Select(c => (
                                    Title: $"{c.CategoryName} (поз.: {c.Materials.Count})",
                                    Rows: c.Materials)).ToList()),

                            AnalyticsExportDimension.Assignee => (
                                "Деталізація розрізу: За відповідальними",
                                FilterDimensionGroupsForPdf(data.ByAssignee, categoryId, compare)),

                            _ => (
                                "Деталізація розрізу: За технікою",
                                FilterDimensionGroupsForPdf(data.ByEquipment, categoryId, compare))
                        };

                        col.Item().PaddingTop(12).Text(sectionTitle).FontSize(10.5f).Bold().FontColor(Colors.Black);
                        if (groups.Count == 0)
                        {
                            col.Item().PaddingTop(4).Text("Дані за обраним розрізом відсутні.").FontSize(9).FontColor(Colors.Black);
                        }
                        else
                        {
                            col.Item().PaddingTop(4).Element(c => RenderDimensionBreakdownTableBw(c, groups, compare));
                        }
                    }
                });

                ConfigureFooter(page);
            });
        }).GeneratePdf();

        return Result<byte[]>.Ok(bytes);
    }

    public async Task<Result> ExportAnalyticsPdfAsync(
        DateTime periodStart,
        DateTime periodEnd,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportAnalyticsPdfAsync(periodStart, periodEnd, new AnalyticsPdfExportOptions(), cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    public async Task<Result> ExportAnalyticsPdfAsync(
        DateTime periodStart,
        DateTime periodEnd,
        string filePath,
        AnalyticsPdfExportOptions options,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportAnalyticsPdfAsync(periodStart, periodEnd, options, cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    public async Task<Result<byte[]>> ExportAnalyticsExcelAsync(
        DateTime periodStart,
        DateTime periodEnd,
        CancellationToken cancellationToken = default)
    {
        var analyticsResult = await analyticsService.GetConsumptionAnalyticsAsync(periodStart, periodEnd, cancellationToken);
        if (analyticsResult.IsFailure)
        {
            return Result<byte[]>.Fail(analyticsResult.Error!);
        }

        var data = analyticsResult.Value;
        var summary = data.Summary;

        using var workbook = new XLWorkbook();

        var wsSummary = workbook.Worksheets.Add("Зведення");
        wsSummary.Cell(1, 1).Value = "Аналітичний звіт витрат матеріалів";
        wsSummary.Range(1, 1, 1, 4).Merge().Style.Font.SetBold().Font.SetFontSize(14);
        wsSummary.Cell(2, 1).Value = $"Поточний період: {summary.CurrentPeriodStart:dd.MM.yyyy} – {summary.CurrentPeriodEnd:dd.MM.yyyy}";
        wsSummary.Cell(3, 1).Value = $"Попередній період: {summary.PreviousPeriodStart:dd.MM.yyyy} – {summary.PreviousPeriodEnd:dd.MM.yyyy}";

        wsSummary.Cell(5, 1).Value = "Показник";
        wsSummary.Cell(5, 2).Value = "Поточний період";
        wsSummary.Cell(5, 3).Value = "Попередній період";
        wsSummary.Cell(5, 4).Value = "Зміна";
        StyleExcelHeaderRow(wsSummary.Range(5, 1, 5, 4));

        wsSummary.Cell(6, 1).Value = "Кількість закритих відомостей";
        wsSummary.Cell(6, 2).Value = summary.CurrentOrderCount;
        wsSummary.Cell(6, 3).Value = summary.PreviousOrderCount;
        wsSummary.Cell(6, 4).Value = $"{summary.OrderCountDelta:+#;-#;0} ({FormatPercent(summary.OrderCountPercentChange)})";

        wsSummary.Cell(7, 1).Value = "Унікальних матеріалів використано";
        wsSummary.Cell(7, 2).Value = summary.UniqueMaterialsUsedCount;
        wsSummary.Cell(7, 3).Value = summary.PreviousUniqueMaterialsUsedCount;
        wsSummary.Cell(7, 4).Value = summary.UniqueMaterialsUsedCount - summary.PreviousUniqueMaterialsUsedCount;

        wsSummary.Cell(8, 1).Value = "Задіяно одиниць техніки";
        wsSummary.Cell(8, 2).Value = summary.EquipmentInvolvedCount;
        wsSummary.Cell(8, 3).Value = summary.PreviousEquipmentInvolvedCount;
        wsSummary.Cell(8, 4).Value = summary.EquipmentInvolvedCount - summary.PreviousEquipmentInvolvedCount;

        wsSummary.Range(6, 1, 8, 4).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        wsSummary.Range(6, 1, 8, 4).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        wsSummary.Column(1).Width = 36;
        wsSummary.Column(2).Width = 18;
        wsSummary.Column(3).Width = 18;
        wsSummary.Column(4).Width = 22;

        var wsMaterials = workbook.Worksheets.Add("За матеріалами");
        WriteAnalyticsRowsWorksheet(wsMaterials, data.Materials);

        var wsCategories = workbook.Worksheets.Add("За категоріями");
        WriteGroupedAnalyticsWorksheet(
            wsCategories,
            data.ByCategory.Select(c => ($"{c.CategoryName} (унікальних: {c.UniqueMaterialsCount})", c.Materials)));

        var wsEquipment = workbook.Worksheets.Add("За технікою");
        WriteGroupedAnalyticsWorksheet(
            wsEquipment,
            data.ByEquipment.Select(e => ($"{e.DimensionName} (відомостей: {e.CurrentOrderCount} / попер.: {e.PreviousOrderCount})", e.Materials)));

        var wsAssignees = workbook.Worksheets.Add("За відповідальними");
        WriteGroupedAnalyticsWorksheet(
            wsAssignees,
            data.ByAssignee.Select(a => ($"{a.DimensionName} (відомостей: {a.CurrentOrderCount} / попер.: {a.PreviousOrderCount})", a.Materials)));

        return Result<byte[]>.Ok(SaveWorkbookToBytes(workbook));
    }

    public async Task<Result> ExportAnalyticsExcelAsync(
        DateTime periodStart,
        DateTime periodEnd,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var result = await ExportAnalyticsExcelAsync(periodStart, periodEnd, cancellationToken);
        return await WriteFileResultAsync(filePath, result, cancellationToken);
    }

    #endregion

    #region Допоміжні методи

    private static void ConfigurePage(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.Margin(1.4f, Unit.Centimetre);
        page.DefaultTextStyle(x => x.FontFamily(FontFamily).FontSize(9).FontColor(Colors.Black));
    }

    private static void ConfigureFooter(PageDescriptor page)
    {
        page.Footer().PaddingTop(4).BorderTop(0.5f).BorderColor(Colors.Black).PaddingTop(3).AlignRight().Text(text =>
        {
            text.DefaultTextStyle(x => x.FontSize(8.5f).FontColor(Colors.Black));
            text.Span("Стор. ");
            text.CurrentPageNumber();
            text.Span(" з ");
            text.TotalPages();
        });
    }

    private static void ExcelHeaderCell(IContainer cell, string text, bool alignRight = false, bool alignCenter = false)
    {
        var styled = cell.Background(MonochromeHeaderBg)
            .Border(GridBorderWidth).BorderColor(Colors.Black)
            .PaddingVertical(3.5f).PaddingHorizontal(4.5f);

        var textItem = alignRight
            ? styled.AlignRight().Text(text)
            : alignCenter
                ? styled.AlignCenter().Text(text)
                : styled.Text(text);

        textItem.FontSize(8.5f).Bold().FontColor(Colors.Black);
    }

    private static void ExcelBodyCell(
        IContainer cell,
        string text,
        bool alignRight = false,
        bool alignCenter = false,
        bool bold = false)
    {
        var styled = cell.Background(Colors.White)
            .Border(GridBorderWidth).BorderColor(Colors.Black)
            .PaddingVertical(3f).PaddingHorizontal(4.5f);

        var textItem = alignRight
            ? styled.AlignRight().Text(text)
            : alignCenter
                ? styled.AlignCenter().Text(text)
                : styled.Text(text);

        textItem.FontSize(8.5f).FontColor(Colors.Black);
        if (bold)
        {
            textItem.Bold();
        }
    }

    private static void ExcelMetaRow(TableDescriptor table, string label, string value)
    {
        table.Cell()
            .Background(MonochromeHeaderBg)
            .Border(GridBorderWidth).BorderColor(Colors.Black)
            .PaddingVertical(3).PaddingHorizontal(5)
            .Text(label).FontSize(9).Bold().FontColor(Colors.Black);

        table.Cell()
            .Background(Colors.White)
            .Border(GridBorderWidth).BorderColor(Colors.Black)
            .PaddingVertical(3).PaddingHorizontal(5)
            .Text(value).FontSize(9).FontColor(Colors.Black);
    }

    private static List<(string Title, IReadOnlyList<MaterialConsumptionRowDto> Rows)> FilterDimensionGroupsForPdf(
        IReadOnlyList<DimensionConsumptionGroupDto> groups,
        int? categoryId,
        bool compare)
    {
        var result = new List<(string, IReadOnlyList<MaterialConsumptionRowDto>)>();
        foreach (var g in groups)
        {
            var rows = g.Materials
                .Where(m => !categoryId.HasValue || m.CategoryId == categoryId.Value)
                .Where(m => compare || m.CurrentQuantity > 0m)
                .ToList();

            if (rows.Count == 0)
            {
                continue;
            }

            var meta = compare
                ? $"{g.DimensionName} (відомостей: {g.CurrentOrderCount}, попередній період: {g.PreviousOrderCount})"
                : $"{g.DimensionName} (відомостей: {g.CurrentOrderCount})";

            result.Add((meta, rows));
        }

        return result;
    }

    private static void RenderAnalyticsMaterialTableBw(
        IContainer container,
        IReadOnlyList<MaterialConsumptionRowDto> rows,
        bool compare)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.ConstantColumn(26);
                c.RelativeColumn(3.2f);
                c.RelativeColumn(1.8f);
                c.ConstantColumn(44);
                c.ConstantColumn(58);
                if (compare)
                {
                    c.ConstantColumn(58);
                    c.ConstantColumn(54);
                    c.ConstantColumn(50);
                }
            });

            table.Header(h =>
            {
                ExcelHeaderCell(h.Cell(), "№", alignCenter: true);
                ExcelHeaderCell(h.Cell(), "Назва");
                ExcelHeaderCell(h.Cell(), "Категорія");
                ExcelHeaderCell(h.Cell(), "Од. вим.", alignCenter: true);
                ExcelHeaderCell(h.Cell(), compare ? "Поточний період" : "Кількість", alignRight: true);
                if (compare)
                {
                    ExcelHeaderCell(h.Cell(), "Попередній період", alignRight: true);
                    ExcelHeaderCell(h.Cell(), "Зміна Δ", alignRight: true);
                    ExcelHeaderCell(h.Cell(), "Зміна %", alignRight: true);
                }
            });

            var index = 1;
            foreach (var r in rows)
            {
                ExcelBodyCell(table.Cell(), index.ToString(UkCulture), alignCenter: true);
                ExcelBodyCell(table.Cell(), r.MaterialName);
                ExcelBodyCell(table.Cell(), r.CategoryName);
                ExcelBodyCell(table.Cell(), r.UnitShortName, alignCenter: true);
                ExcelBodyCell(table.Cell(), FormatQuantity(r.CurrentQuantity, r.DecimalPlaces), alignRight: true);
                if (compare)
                {
                    ExcelBodyCell(table.Cell(), FormatQuantity(r.PreviousQuantity, r.DecimalPlaces), alignRight: true);
                    ExcelBodyCell(table.Cell(), FormatSignedQuantity(r.AbsoluteDelta, r.DecimalPlaces), alignRight: true);
                    ExcelBodyCell(table.Cell(), FormatPercent(r.PercentDelta), alignRight: true);
                }

                index++;
            }
        });
    }

    private static void RenderDimensionBreakdownTableBw(
        IContainer container,
        List<(string Title, IReadOnlyList<MaterialConsumptionRowDto> Rows)> groups,
        bool compare)
    {
        var colCount = (uint)(compare ? 6 : 4);
        container.Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.ConstantColumn(28);
                c.RelativeColumn();
                c.ConstantColumn(52);
                c.ConstantColumn(68);
                if (compare)
                {
                    c.ConstantColumn(68);
                    c.ConstantColumn(62);
                }
            });

            table.Header(h =>
            {
                ExcelHeaderCell(h.Cell(), "№", alignCenter: true);
                ExcelHeaderCell(h.Cell(), "Назва");
                ExcelHeaderCell(h.Cell(), "Од. вим.", alignCenter: true);
                ExcelHeaderCell(h.Cell(), compare ? "Поточний" : "Кількість", alignRight: true);
                if (compare)
                {
                    ExcelHeaderCell(h.Cell(), "Попередній", alignRight: true);
                    ExcelHeaderCell(h.Cell(), "Зміна Δ", alignRight: true);
                }
            });

            foreach (var (title, rows) in groups)
            {
                table.Cell().ColumnSpan(colCount)
                    .Background(MonochromeHeaderBg)
                    .Border(GridBorderWidth).BorderColor(Colors.Black)
                    .PaddingVertical(3.5f).PaddingHorizontal(5)
                    .Text(title).FontSize(9).Bold().FontColor(Colors.Black);

                var index = 1;
                foreach (var r in rows)
                {
                    ExcelBodyCell(table.Cell(), index.ToString(UkCulture), alignCenter: true);
                    ExcelBodyCell(table.Cell(), r.MaterialName);
                    ExcelBodyCell(table.Cell(), r.UnitShortName, alignCenter: true);
                    ExcelBodyCell(table.Cell(), FormatQuantity(r.CurrentQuantity, r.DecimalPlaces), alignRight: true);
                    if (compare)
                    {
                        ExcelBodyCell(table.Cell(), FormatQuantity(r.PreviousQuantity, r.DecimalPlaces), alignRight: true);
                        ExcelBodyCell(table.Cell(), FormatSignedQuantity(r.AbsoluteDelta, r.DecimalPlaces), alignRight: true);
                    }

                    index++;
                }
            }
        });
    }

    private static void WriteAnalyticsRowsWorksheet(IXLWorksheet ws, IReadOnlyList<MaterialConsumptionRowDto> rows)
    {
        ws.Cell(1, 1).Value = "Матеріал";
        ws.Cell(1, 2).Value = "Категорія";
        ws.Cell(1, 3).Value = "Од. виміру";
        ws.Cell(1, 4).Value = "Поточний період";
        ws.Cell(1, 5).Value = "Попередній період";
        ws.Cell(1, 6).Value = "Абсолютна зміна";
        ws.Cell(1, 7).Value = "Зміна, %";
        StyleExcelHeaderRow(ws.Range(1, 1, 1, 7));

        var row = 2;
        foreach (var r in rows)
        {
            var fmt = BuildExcelNumberFormat(r.DecimalPlaces);
            ws.Cell(row, 1).Value = r.MaterialName;
            ws.Cell(row, 2).Value = r.CategoryName;
            ws.Cell(row, 3).Value = r.UnitShortName;
            ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 4).Value = r.CurrentQuantity;
            ws.Cell(row, 4).Style.NumberFormat.Format = fmt;
            ws.Cell(row, 5).Value = r.PreviousQuantity;
            ws.Cell(row, 5).Style.NumberFormat.Format = fmt;
            ws.Cell(row, 6).Value = r.AbsoluteDelta;
            ws.Cell(row, 6).Style.NumberFormat.Format = fmt;
            ws.Cell(row, 7).Value = FormatPercent(r.PercentDelta);
            ws.Cell(row, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            ws.Range(row, 1, row, 7).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            ws.Range(row, 1, row, 7).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            row++;
        }

        ws.Column(1).Width = 40;
        ws.Column(2).Width = 28;
        ws.Column(3).Width = 12;
        ws.Column(4).Width = 18;
        ws.Column(5).Width = 18;
        ws.Column(6).Width = 18;
        ws.Column(7).Width = 14;
    }

    private static void WriteGroupedAnalyticsWorksheet(
        IXLWorksheet ws,
        IEnumerable<(string GroupTitle, IReadOnlyList<MaterialConsumptionRowDto> Rows)> groups)
    {
        ws.Cell(1, 1).Value = "Матеріал";
        ws.Cell(1, 2).Value = "Од. виміру";
        ws.Cell(1, 3).Value = "Поточний період";
        ws.Cell(1, 4).Value = "Попередній період";
        ws.Cell(1, 5).Value = "Абсолютна зміна";
        ws.Cell(1, 6).Value = "Зміна, %";
        StyleExcelHeaderRow(ws.Range(1, 1, 1, 6));

        var row = 2;
        foreach (var (title, rows) in groups)
        {
            ws.Cell(row, 1).Value = title;
            var groupRange = ws.Range(row, 1, row, 6).Merge();
            groupRange.Style.Font.SetBold();
            groupRange.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#EEF2F7"));
            groupRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            row++;

            foreach (var r in rows)
            {
                var fmt = BuildExcelNumberFormat(r.DecimalPlaces);
                ws.Cell(row, 1).Value = r.MaterialName;
                ws.Cell(row, 2).Value = r.UnitShortName;
                ws.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 3).Value = r.CurrentQuantity;
                ws.Cell(row, 3).Style.NumberFormat.Format = fmt;
                ws.Cell(row, 4).Value = r.PreviousQuantity;
                ws.Cell(row, 4).Style.NumberFormat.Format = fmt;
                ws.Cell(row, 5).Value = r.AbsoluteDelta;
                ws.Cell(row, 5).Style.NumberFormat.Format = fmt;
                ws.Cell(row, 6).Value = FormatPercent(r.PercentDelta);
                ws.Cell(row, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                ws.Range(row, 1, row, 6).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                ws.Range(row, 1, row, 6).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                row++;
            }
        }

        ws.Column(1).Width = 42;
        ws.Column(2).Width = 12;
        ws.Column(3).Width = 18;
        ws.Column(4).Width = 18;
        ws.Column(5).Width = 18;
        ws.Column(6).Width = 14;
    }

    private static void StyleExcelHeaderRow(IXLRange range)
    {
        range.Style.Font.SetBold();
        range.Style.Fill.SetBackgroundColor(XLColor.FromHtml("#D9E2EC"));
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
    }

    private static string BuildExcelNumberFormat(int decimalPlaces) =>
        decimalPlaces <= 0 ? "#,##0" : $"#,##0.{new string('0', decimalPlaces)}";

    private static string FormatQuantity(decimal value, int decimalPlaces)
    {
        var format = decimalPlaces <= 0 ? "0" : $"0.{new string('0', decimalPlaces)}";
        return value.ToString(format, UkCulture);
    }

    private static string FormatSignedQuantity(decimal value, int decimalPlaces)
    {
        var formatted = FormatQuantity(Math.Abs(value), decimalPlaces);
        return value > 0m ? $"+{formatted}" : value < 0m ? $"-{formatted}" : formatted;
    }

    private static string FormatPercent(decimal? percent) =>
        percent is null ? "—" : $"{(percent > 0m ? "+" : string.Empty)}{percent.Value.ToString("0.0", UkCulture)}%";

    private static string NormalizeHexColor(string? hex) =>
        !string.IsNullOrWhiteSpace(hex) && hex.StartsWith('#') && (hex.Length == 7 || hex.Length == 9)
            ? hex
            : "#3B82F6";

    private static byte[] SaveWorkbookToBytes(XLWorkbook workbook)
    {
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static async Task<Result> WriteFileResultAsync(
        string filePath,
        Result<byte[]> contentResult,
        CancellationToken cancellationToken)
    {
        if (contentResult.IsFailure)
        {
            return Result.Fail(contentResult.Error!);
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result.Fail(Error.Validation("Шлях до файлу експорту не вказано."));
        }

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllBytesAsync(filePath, contentResult.Value, cancellationToken);
        return Result.Ok();
    }

    #endregion
}
