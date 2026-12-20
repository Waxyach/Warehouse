using System.Diagnostics;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;
using Xunit;
using Xunit.Abstractions;

namespace Warehouse.Tests;

[CollectionDefinition("Performance", DisableParallelization = true)]
public sealed class PerformanceCollectionDefinition;

public sealed class LargeDatabaseFixture : IAsyncLifetime
{
    public const int CategoriesCount = 30;
    public const int MaterialsCount = 5_000;
    public const int ClosedOrdersCount = 220;
    public const int ActiveOrdersCount = 15;

    private static readonly string[] Palette =
    [
        "#3B82F6", "#10B981", "#F59E0B", "#EF4444", "#8B5CF6", "#06B6D4",
        "#EC4899", "#64748B", "#0D9488", "#F97316", "#6366F1", "#84CC16"
    ];

    private static readonly string[] MaterialPrefixes =
    [
        "Кабель силовий ВВГнг",
        "Болт оцинкований М8",
        "Олива індустріальна І-40А",
        "Шайба пружинна DIN 127",
        "Труба сталева профільна",
        "Мастило літієве Літол-24",
        "Фільтр масляний гідравлічний",
        "Електрод зварювальний АНО-21",
        "Сальник армований NBR",
        "Хомут черв'ячний нержавіючий"
    ];

    internal TestHarness Harness { get; private set; } = null!;

    public int FirstCategoryId { get; private set; }

    public int FirstClosedOrderId { get; private set; }

    public long SeedElapsedMs { get; private set; }

    public async Task InitializeAsync()
    {
        var sw = Stopwatch.StartNew();
        Harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await Harness.InitializeAsync(seed: false);
        await Harness.ConfigureIsolatedBackupsAsync();

        var now = Harness.Time.GetLocalNow().DateTime;

        await using var db = await Harness.DbContextFactory.CreateDbContextAsync();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        await using var tx = await db.Database.BeginTransactionAsync();

        // 1. Одиниці виміру (базові + похідні)
        var pcs = new MeasurementUnit { Name = "Штука", ShortName = "шт.", DecimalPlaces = 0, FactorToBase = 1m };
        var pack = new MeasurementUnit { Name = "Упаковка", ShortName = "уп.", DecimalPlaces = 0, FactorToBase = 1m };
        var meter = new MeasurementUnit { Name = "Метр", ShortName = "м", DecimalPlaces = 2, FactorToBase = 1m };
        var kg = new MeasurementUnit { Name = "Кілограм", ShortName = "кг", DecimalPlaces = 3, FactorToBase = 1m };
        var liter = new MeasurementUnit { Name = "Літр", ShortName = "л", DecimalPlaces = 2, FactorToBase = 1m };
        db.MeasurementUnits.AddRange(pcs, pack, meter, kg, liter);
        await db.SaveChangesAsync();

        var cm = new MeasurementUnit { Name = "Сантиметр", ShortName = "см", DecimalPlaces = 1, BaseUnitId = meter.Id, FactorToBase = 0.01m };
        var mm = new MeasurementUnit { Name = "Міліметр", ShortName = "мм", DecimalPlaces = 0, BaseUnitId = meter.Id, FactorToBase = 0.001m };
        var gram = new MeasurementUnit { Name = "Грам", ShortName = "г", DecimalPlaces = 0, BaseUnitId = kg.Id, FactorToBase = 0.001m };
        var ml = new MeasurementUnit { Name = "Мілілітр", ShortName = "мл", DecimalPlaces = 0, BaseUnitId = liter.Id, FactorToBase = 0.001m };
        db.MeasurementUnits.AddRange(cm, mm, gram, ml);

        // 2. 30 категорій
        var categories = new List<Category>(CategoriesCount);
        for (var i = 1; i <= CategoriesCount; i++)
        {
            categories.Add(new Category
            {
                Name = $"Категорія {i:D2} — Складська група",
                ColorHex = Palette[(i - 1) % Palette.Length],
                SortOrder = i - 1
            });
        }
        db.Categories.AddRange(categories);

        // 3. 15 одиниць техніки та 15 відповідальних
        var equipmentList = new List<Equipment>(15);
        var assigneeList = new List<Assignee>(15);
        for (var i = 1; i <= 15; i++)
        {
            equipmentList.Add(new Equipment { Name = $"Техніка промислова №{i:D2}", Notes = $"Дільниця №{(i % 5) + 1}" });
            assigneeList.Add(new Assignee { Name = $"Бригада ремонтна №{i:D2}", Notes = $"Зміна {(i % 3) + 1}" });
        }
        db.Equipment.AddRange(equipmentList);
        db.Assignees.AddRange(assigneeList);
        await db.SaveChangesAsync();

        FirstCategoryId = categories[0].Id;

        // 4. 5 000 матеріалів та початкові транзакції батчами по 500
        var baseUnits = new[] { meter, pcs, liter, pcs, meter, kg, pcs, kg, pcs, pack };
        var allMaterials = new List<Material>(MaterialsCount);
        var seedDate = now.AddDays(-180);

        for (var offset = 0; offset < MaterialsCount; offset += 500)
        {
            var chunk = new List<Material>(500);
            var end = Math.Min(MaterialsCount, offset + 500);
            for (var i = offset; i < end; i++)
            {
                var prefix = MaterialPrefixes[i % MaterialPrefixes.Length];
                var unit = baseUnits[i % baseUnits.Length];
                var cat = categories[i % CategoriesCount];
                var qty = unit.DecimalPlaces == 0
                    ? 100m + (i % 500)
                    : Math.Round(50m + (i % 300) + (i % 97) * 0.01m, unit.DecimalPlaces, MidpointRounding.AwayFromZero);

                var mat = new Material
                {
                    Name = $"{prefix} №{i + 1:D5}",
                    CategoryId = cat.Id,
                    UnitId = unit.Id,
                    Quantity = qty
                };
                chunk.Add(mat);
                allMaterials.Add(mat);
                db.Materials.Add(mat);
            }

            await db.SaveChangesAsync();

            foreach (var mat in chunk)
            {
                var unitShort = baseUnits.First(u => u.Id == mat.UnitId).ShortName;
                db.StockTransactions.Add(new StockTransaction
                {
                    MaterialId = mat.Id,
                    DeltaQuantity = mat.Quantity,
                    BalanceAfter = mat.Quantity,
                    UnitShortName = unitShort,
                    OperationType = StockOperationType.InitialBalance,
                    Comment = "Початкове наповнення для навантажувального тесту",
                    CreatedAt = seedDate
                });
            }

            await db.SaveChangesAsync();
        }

        // 5. 220 закритих відомостей (рівномірно за 120 днів) + 15 активних
        var orders = new List<RepairOrder>(ClosedOrdersCount + ActiveOrdersCount);
        var orderWriteOffTxs = new List<StockTransaction>(ClosedOrdersCount * 4);

        for (var i = 0; i < ClosedOrdersCount; i++)
        {
            var daysAgo = (i * 120) / ClosedOrdersCount; // 0..119 днів тому
            var closedAt = now.AddDays(-daysAgo).AddMinutes(-(i % 60));
            var order = new RepairOrder
            {
                OrderNumber = $"РВ-2026-{i + 1:D4}",
                Status = RepairOrderStatus.Closed,
                AssigneeId = assigneeList[i % assigneeList.Count].Id,
                EquipmentId = equipmentList[i % equipmentList.Count].Id,
                Description = $"Плановий ремонт вузла #{i + 1}",
                CreatedAt = closedAt.AddHours(-4),
                ClosedAt = closedAt,
                IsArchived = i >= 180
            };

            for (var k = 0; k < 4; k++)
            {
                var matIdx = (i * 17 + k * 13) % MaterialsCount;
                var mat = allMaterials[matIdx];

                // Використовуємо похідні одиниці для перевірки реального перерахунку в аналітиці
                int itemUnitId;
                decimal itemQty;
                decimal deltaInMatUnit;
                string matUnitShort;

                if (mat.UnitId == meter.Id)
                {
                    itemUnitId = k % 2 == 0 ? cm.Id : mm.Id;
                    itemQty = k % 2 == 0 ? 150m : 500m;
                    deltaInMatUnit = k % 2 == 0 ? 1.50m : 0.50m;
                    matUnitShort = meter.ShortName;
                }
                else if (mat.UnitId == kg.Id)
                {
                    itemUnitId = gram.Id;
                    itemQty = 750m;
                    deltaInMatUnit = 0.750m;
                    matUnitShort = kg.ShortName;
                }
                else if (mat.UnitId == liter.Id)
                {
                    itemUnitId = ml.Id;
                    itemQty = 1250m;
                    deltaInMatUnit = 1.25m;
                    matUnitShort = liter.ShortName;
                }
                else
                {
                    itemUnitId = mat.UnitId;
                    itemQty = 3m;
                    deltaInMatUnit = 3m;
                    matUnitShort = mat.UnitId == pack.Id ? pack.ShortName : pcs.ShortName;
                }

                order.Items.Add(new RepairOrderItem
                {
                    MaterialId = mat.Id,
                    UnitId = itemUnitId,
                    Quantity = itemQty
                });

                orderWriteOffTxs.Add(new StockTransaction
                {
                    MaterialId = mat.Id,
                    DeltaQuantity = -deltaInMatUnit,
                    BalanceAfter = mat.Quantity,
                    UnitShortName = matUnitShort,
                    OperationType = StockOperationType.RepairWriteOff,
                    RepairOrder = order,
                    Comment = $"Списання за відомістю № {order.OrderNumber}",
                    CreatedAt = closedAt
                });
            }

            orders.Add(order);
            db.RepairOrders.Add(order);
        }

        for (var i = 0; i < ActiveOrdersCount; i++)
        {
            var seq = ClosedOrdersCount + i + 1;
            var mat = allMaterials[i * 10];
            var order = new RepairOrder
            {
                OrderNumber = $"РВ-2026-{seq:D4}",
                Status = RepairOrderStatus.Active,
                AssigneeId = assigneeList[i % assigneeList.Count].Id,
                EquipmentId = equipmentList[i % equipmentList.Count].Id,
                Description = $"Активна заявка #{i + 1}",
                CreatedAt = now.AddHours(-(i + 1)),
                ClosedAt = null
            };
            order.Items.Add(new RepairOrderItem
            {
                MaterialId = mat.Id,
                UnitId = mat.UnitId,
                Quantity = 2m
            });
            orders.Add(order);
            db.RepairOrders.Add(order);
        }

        await db.SaveChangesAsync();
        db.StockTransactions.AddRange(orderWriteOffTxs);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        FirstClosedOrderId = orders[0].Id;
        sw.Stop();
        SeedElapsedMs = sw.ElapsedMilliseconds;
    }

    public Task DisposeAsync()
    {
        Harness.Dispose();
        return Task.CompletedTask;
    }
}

[Collection("Performance")]
public sealed class PerformanceTests(LargeDatabaseFixture fixture, ITestOutputHelper output)
    : IClassFixture<LargeDatabaseFixture>
{
    [Fact]
    public async Task CatalogSearchAndFilter_On5000Materials_CompletesAndLogsTimings()
    {
        output.WriteLine($"[PERF] Генерація тестової БД (5 000 матеріалів, 30 категорій, 220 закритих + 15 активних відомостей): {fixture.SeedElapsedMs} мс");

        var sw = Stopwatch.StartNew();
        var fullCatalog = await fixture.Harness.Stock.GetCatalogAsync();
        var fullCatalogMs = sw.ElapsedMilliseconds;

        sw.Restart();
        var searchCatalog = await fixture.Harness.Stock.GetCatalogAsync(new StockFilter(SearchText: "Кабель"));
        var searchCatalogMs = sw.ElapsedMilliseconds;

        sw.Restart();
        var categoryCatalog = await fixture.Harness.Stock.GetCatalogAsync(new StockFilter(CategoryId: fixture.FirstCategoryId));
        var categoryCatalogMs = sw.ElapsedMilliseconds;

        sw.Restart();
        var flatMaterials = await fixture.Harness.Stock.GetMaterialsAsync();
        var flatMaterialsMs = sw.ElapsedMilliseconds;

        output.WriteLine($"[PERF] GetCatalogAsync() повний (5 000 мат., 30 кат.): {fullCatalogMs} мс");
        output.WriteLine($"[PERF] GetCatalogAsync(SearchText='Кабель'): {searchCatalogMs} мс (знайдено {searchCatalog.Sum(g => g.Materials.Count)} позицій)");
        output.WriteLine($"[PERF] GetCatalogAsync(CategoryId={fixture.FirstCategoryId}): {categoryCatalogMs} мс (знайдено {categoryCatalog.Sum(g => g.Materials.Count)} позицій)");
        output.WriteLine($"[PERF] GetMaterialsAsync() повний: {flatMaterialsMs} мс");

        Assert.Equal(LargeDatabaseFixture.CategoriesCount, fullCatalog.Count);
        Assert.Equal(LargeDatabaseFixture.MaterialsCount, fullCatalog.Sum(g => g.Materials.Count));
        Assert.Equal(LargeDatabaseFixture.MaterialsCount, flatMaterials.Count);
        Assert.Equal(500, searchCatalog.Sum(g => g.Materials.Count));
        Assert.Single(categoryCatalog);
        Assert.True(fullCatalogMs < 5_000, $"Завантаження каталогу занадто повільне: {fullCatalogMs} мс");
    }

    [Fact]
    public async Task Analytics_On5000MaterialsAnd220Orders_AcrossPeriods_LogsTimings()
    {
        var end = new DateTime(2026, 6, 15);
        var periods = new (string Label, int Days)[]
        {
            ("7 днів", 7),
            ("30 днів", 30),
            ("90 днів", 90),
            ("365 днів", 365)
        };

        foreach (var (label, days) in periods)
        {
            var start = end.AddDays(-(days - 1));
            var sw = Stopwatch.StartNew();
            var res = await fixture.Harness.Analytics.GetConsumptionAnalyticsAsync(start, end);
            sw.Stop();

            Assert.True(res.IsSuccess);
            Assert.True(res.Value.Summary.CurrentOrderCount > 0);
            Assert.NotEmpty(res.Value.Materials);
            Assert.NotEmpty(res.Value.ByCategory);
            Assert.NotEmpty(res.Value.ByEquipment);
            Assert.NotEmpty(res.Value.ByAssignee);

            output.WriteLine(
                $"[PERF] AnalyticsService ({label}): {sw.ElapsedMilliseconds} мс | " +
                $"відомостей (поточ./попер.): {res.Value.Summary.CurrentOrderCount}/{res.Value.Summary.PreviousOrderCount}, " +
                $"унікальних матеріалів: {res.Value.Materials.Count}");

            Assert.True(sw.ElapsedMilliseconds < 5_000, $"Аналітика за {label} занадто повільна: {sw.ElapsedMilliseconds} мс");
        }
    }

    [Fact]
    public async Task Export_PdfAndExcel_OnLargeDataset_LogsTimings()
    {
        var periodEnd = new DateTime(2026, 6, 15);
        var periodStart = periodEnd.AddDays(-89);

        // 1. Excel залишків (5 000 позицій)
        var sw = Stopwatch.StartNew();
        var stockXlsx = await fixture.Harness.Export.ExportStockExcelAsync();
        var stockXlsxMs = sw.ElapsedMilliseconds;
        Assert.True(stockXlsx.IsSuccess);
        using (var wb = new XLWorkbook(new MemoryStream(stockXlsx.Value)))
        {
            Assert.NotNull(wb.Worksheet("Залишки на складі"));
        }

        // 2. PDF залишків (5 000 позицій)
        sw.Restart();
        var stockPdf = await fixture.Harness.Export.ExportStockPdfAsync();
        var stockPdfMs = sw.ElapsedMilliseconds;
        Assert.True(stockPdf.IsSuccess);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(stockPdf.Value, 0, 5));

        // 3. Excel аналітики (90 днів)
        sw.Restart();
        var analyticsXlsx = await fixture.Harness.Export.ExportAnalyticsExcelAsync(periodStart, periodEnd);
        var analyticsXlsxMs = sw.ElapsedMilliseconds;
        Assert.True(analyticsXlsx.IsSuccess);
        using (var wb = new XLWorkbook(new MemoryStream(analyticsXlsx.Value)))
        {
            Assert.Equal(5, wb.Worksheets.Count);
        }

        // 4. PDF аналітики (90 днів)
        sw.Restart();
        var analyticsPdf = await fixture.Harness.Export.ExportAnalyticsPdfAsync(periodStart, periodEnd);
        var analyticsPdfMs = sw.ElapsedMilliseconds;
        Assert.True(analyticsPdf.IsSuccess);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(analyticsPdf.Value, 0, 5));

        // 5. Ремонтна відомість PDF + Excel
        sw.Restart();
        var orderPdf = await fixture.Harness.Export.ExportRepairOrderPdfAsync(fixture.FirstClosedOrderId);
        var orderPdfMs = sw.ElapsedMilliseconds;
        Assert.True(orderPdf.IsSuccess);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(orderPdf.Value, 0, 5));

        sw.Restart();
        var orderXlsx = await fixture.Harness.Export.ExportRepairOrderExcelAsync(fixture.FirstClosedOrderId);
        var orderXlsxMs = sw.ElapsedMilliseconds;
        Assert.True(orderXlsx.IsSuccess);

        output.WriteLine($"[PERF] ExportStockExcelAsync (5 000 мат.): {stockXlsxMs} мс ({stockXlsx.Value.Length / 1024} КБ)");
        output.WriteLine($"[PERF] ExportStockPdfAsync (5 000 мат.): {stockPdfMs} мс ({stockPdf.Value.Length / 1024} КБ)");
        output.WriteLine($"[PERF] ExportAnalyticsExcelAsync (90 дн.): {analyticsXlsxMs} мс ({analyticsXlsx.Value.Length / 1024} КБ)");
        output.WriteLine($"[PERF] ExportAnalyticsPdfAsync (90 дн.): {analyticsPdfMs} мс ({analyticsPdf.Value.Length / 1024} КБ)");
        output.WriteLine($"[PERF] ExportRepairOrderPdfAsync: {orderPdfMs} мс | ExportRepairOrderExcelAsync: {orderXlsxMs} мс");
    }

    [Fact]
    public async Task BackupAndRestore_On5000MaterialsDatabase_LogsTimings()
    {
        var backupPath = Path.Combine(fixture.Harness.TempDirectory, "large_backup.zip");

        var sw = Stopwatch.StartNew();
        var created = await fixture.Harness.Backup.CreateBackupAsync(backupPath);
        var createMs = sw.ElapsedMilliseconds;

        Assert.True(created.IsSuccess);
        Assert.Equal(LargeDatabaseFixture.MaterialsCount, created.Value.MaterialsCount);
        Assert.Equal(LargeDatabaseFixture.CategoriesCount, created.Value.CategoriesCount);
        Assert.Equal(LargeDatabaseFixture.ClosedOrdersCount + LargeDatabaseFixture.ActiveOrdersCount, created.Value.RepairOrdersCount);

        var zipSizeKb = new FileInfo(backupPath).Length / 1024;

        // Відновлюємо в окрему ізольовану БД, щоб не мутувати фікстуру
        using var targetHarness = new TestHarness();
        await targetHarness.InitializeAsync(seed: false);
        await targetHarness.ConfigureIsolatedBackupsAsync();

        sw.Restart();
        var restored = await targetHarness.Backup.RestoreBackupAsync(backupPath);
        var restoreMs = sw.ElapsedMilliseconds;

        Assert.True(restored.IsSuccess);
        Assert.Equal(LargeDatabaseFixture.MaterialsCount, restored.Value.MaterialsCount);
        Assert.Equal(LargeDatabaseFixture.CategoriesCount, restored.Value.CategoriesCount);
        Assert.Equal(created.Value.RepairOrdersCount, restored.Value.RepairOrdersCount);
        Assert.Equal(created.Value.RepairOrderItemsCount, restored.Value.RepairOrderItemsCount);
        Assert.Equal(created.Value.StockTransactionsCount, restored.Value.StockTransactionsCount);

        var restoredMaterialsCount = (await targetHarness.Stock.GetMaterialsAsync()).Count;
        Assert.Equal(LargeDatabaseFixture.MaterialsCount, restoredMaterialsCount);

        output.WriteLine($"[PERF] CreateBackupAsync (5 000 мат., 235 відом.): {createMs} мс (ZIP = {zipSizeKb} КБ)");
        output.WriteLine($"[PERF] RestoreBackupAsync (5 000 мат., 235 відом.): {restoreMs} мс");
    }

    [Fact]
    public async Task BulkExcelImport_5000Materials_PreviewAndExecute_LogsTimings()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);
        await harness.ConfigureIsolatedBackupsAsync();

        var excelPath = Path.Combine(harness.TempDirectory, "Bulk5000.xlsx");
        var swGen = Stopwatch.StartNew();
        GenerateLargeWorkbook(excelPath, categoriesCount: 30, materialsCount: 5_000);
        swGen.Stop();

        var options = new ExcelImportOptions(
            Mode: ExcelImportMode.ReplaceStock,
            MergeDuplicatesInCategory: false,
            UseAppColorPalette: true);

        var sw = Stopwatch.StartNew();
        var preview = await harness.ExcelImport.PreviewExcelImportAsync(excelPath, options);
        var previewMs = sw.ElapsedMilliseconds;

        Assert.True(preview.IsSuccess);
        Assert.Equal(30, preview.Value.CategoriesCount);
        Assert.Equal(5_000, preview.Value.MaterialsCount);

        sw.Restart();
        var executed = await harness.ExcelImport.ExecuteExcelImportAsync(excelPath, options);
        var executeMs = sw.ElapsedMilliseconds;

        Assert.True(executed.IsSuccess);
        Assert.Equal(30, executed.Value.CategoriesImported);
        Assert.Equal(5_000, executed.Value.MaterialsImported);
        Assert.True(File.Exists(executed.Value.SafetyBackupPath));
        Assert.StartsWith("pre_import_", Path.GetFileName(executed.Value.SafetyBackupPath), StringComparison.OrdinalIgnoreCase);

        var dbCount = (await harness.Stock.GetMaterialsAsync()).Count;
        Assert.Equal(5_000, dbCount);

        output.WriteLine($"[PERF] Генерація Excel 5 000 рядків: {swGen.ElapsedMilliseconds} мс");
        output.WriteLine($"[PERF] PreviewExcelImportAsync (5 000 рядків): {previewMs} мс");
        output.WriteLine($"[PERF] ExecuteExcelImportAsync (5 000 рядків, ReplaceStock + pre_import): {executeMs} мс");
    }

    private static void GenerateLargeWorkbook(string path, int categoriesCount, int materialsCount)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Склад");

        ws.Cell(1, 1).Value = "№";
        ws.Cell(1, 2).Value = "Найменування";
        ws.Cell(1, 3).Value = "Од. вим.";
        ws.Cell(1, 4).Value = "Залишок";

        var units = new[] { "шт.", "м", "кг", "л", "компл.", "м.п." };
        var perCategory = materialsCount / categoriesCount;
        var remainder = materialsCount % categoriesCount;

        var row = 2;
        var globalIndex = 1;
        for (var c = 1; c <= categoriesCount; c++)
        {
            ws.Cell(row, 1).Value = c;
            ws.Cell(row, 2).Value = $"Імпортована категорія {c:D2}";
            ws.Cell(row, 2).Style.Font.Bold = true;
            row++;

            var countInCat = perCategory + (c <= remainder ? 1 : 0);
            for (var m = 0; m < countInCat; m++)
            {
                var unit = units[globalIndex % units.Length];
                ws.Cell(row, 2).Value = $"Матеріал імпорту №{globalIndex:D5}";
                ws.Cell(row, 3).Value = unit;
                ws.Cell(row, 4).Value = unit == "шт." ? (globalIndex % 200) + 1 : Math.Round(1.5 + (globalIndex % 50) * 0.25, 2);
                row++;
                globalIndex++;
            }
        }

        wb.SaveAs(path);
    }
}

