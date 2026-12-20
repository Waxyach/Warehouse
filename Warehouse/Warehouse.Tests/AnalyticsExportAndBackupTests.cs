using System.Text;
using ClosedXML.Excel;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Domain.Enums;
using Xunit;

namespace Warehouse.Tests;

public sealed class AnalyticsExportAndBackupTests
{
    [Fact]
    public async Task Analytics_ComparesCurrentVsPreviousPeriod_OnlyClosedOrders_WithUnitConversion()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: true);

        // Поточний 30-денний період: 2026-05-17 .. 2026-06-15 (2 закриті відомості: -12 дн., -5 дн. + 1 чернетка ігнорується)
        // Попередній 30-денний період: 2026-04-17 .. 2026-05-16 (1 закрита відомість: -38 дн.)
        var start = new DateTime(2026, 5, 17);
        var end = new DateTime(2026, 6, 15);

        var result = await harness.Analytics.GetConsumptionAnalyticsAsync(start, end);
        Assert.True(result.IsSuccess);

        var data = result.Value;
        Assert.Equal(2, data.Summary.CurrentOrderCount);
        Assert.Equal(1, data.Summary.PreviousOrderCount);
        Assert.Equal(1, data.Summary.OrderCountDelta);
        Assert.Equal(100.0m, data.Summary.OrderCountPercentChange);

        // Моторна олива: поточний період 1500 мл = 1.50 л; попередній період 4.50 л -> дельта -3.00 л (-66.7%)
        var oilRow = data.Materials.Single(m => m.MaterialName.Contains("Моторна олива"));
        Assert.Equal(1.50m, oilRow.CurrentQuantity);
        Assert.Equal(4.50m, oilRow.PreviousQuantity);
        Assert.Equal(-3.00m, oilRow.AbsoluteDelta);
        Assert.Equal(-66.7m, oilRow.PercentDelta);

        // Кабель: поточний період 250 см = 2.50 м (чернетка на 150 см НЕ враховується!)
        var cableRow = data.Materials.Single(m => m.MaterialName.Contains("Кабель"));
        Assert.Equal(2.50m, cableRow.CurrentQuantity);
        Assert.Equal(0m, cableRow.PreviousQuantity);
        Assert.Null(cableRow.PercentDelta);

        Assert.NotEmpty(data.ByEquipment);
        Assert.NotEmpty(data.ByCategory);
        Assert.NotEmpty(data.ByAssignee);

        var transactions = await harness.Analytics.GetStockTransactionsAsync(
            new StockTransactionFilter(OperationType: StockOperationType.RepairWriteOff));
        Assert.NotEmpty(transactions);
    }

    [Fact]
    public async Task Export_GeneratesValidPdfAndExcel_ForStockOrderAndAnalytics()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: true);

        var orders = await harness.RepairOrders.GetOrdersAsync();
        var firstOrderId = orders[0].Id;
        var periodStart = new DateTime(2026, 5, 17);
        var periodEnd = new DateTime(2026, 6, 15);

        var stockPdf = await harness.Export.ExportStockPdfAsync();
        var orderPdf = await harness.Export.ExportRepairOrderPdfAsync(firstOrderId);
        var analyticsPdf = await harness.Export.ExportAnalyticsPdfAsync(periodStart, periodEnd);

        AssertValidPdf(stockPdf.Value);
        AssertValidPdf(orderPdf.Value);
        AssertValidPdf(analyticsPdf.Value);

        var stockXlsx = await harness.Export.ExportStockExcelAsync();
        Assert.True(stockXlsx.IsSuccess);
        using (var wb = new XLWorkbook(new MemoryStream(stockXlsx.Value)))
        {
            var ws = wb.Worksheet("Залишки на складі");
            Assert.Contains("Відомість залишків", ws.Cell(1, 1).GetString());
            Assert.Equal("Од. виміру", ws.Cell(4, 3).GetString());
            Assert.Equal("Залишок", ws.Cell(4, 4).GetString());
        }

        var orderXlsx = await harness.Export.ExportRepairOrderExcelAsync(firstOrderId);
        Assert.True(orderXlsx.IsSuccess);
        using (var wb = new XLWorkbook(new MemoryStream(orderXlsx.Value)))
        {
            var ws = wb.Worksheet("Ремонтна відомість");
            Assert.Contains("Ремонтна відомість №", ws.Cell(1, 1).GetString());
        }

        var analyticsXlsx = await harness.Export.ExportAnalyticsExcelAsync(periodStart, periodEnd);
        Assert.True(analyticsXlsx.IsSuccess);
        using (var wb = new XLWorkbook(new MemoryStream(analyticsXlsx.Value)))
        {
            Assert.NotNull(wb.Worksheet("Зведення"));
            Assert.NotNull(wb.Worksheet("За матеріалами"));
            Assert.NotNull(wb.Worksheet("За категоріями"));
            Assert.NotNull(wb.Worksheet("За технікою"));
            Assert.NotNull(wb.Worksheet("За відповідальними"));
        }
    }

    [Fact]
    public async Task BackupAndRestore_RoundTripsFullDatabase_AndClearsUndoStack()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var initialMaterialsCount = (await harness.Stock.GetMaterialsAsync()).Count;
        await harness.InitializeAsync(seed: true);
        Assert.Equal(initialMaterialsCount, (await harness.Stock.GetMaterialsAsync()).Count);

        var backupPath = Path.Combine(harness.TempDirectory, "backup.zip");
        var created = await harness.Backup.CreateBackupAsync(backupPath);
        Assert.True(created.IsSuccess);
        Assert.True(File.Exists(backupPath));

        // Змінюємо дані в БД і наповнюємо стек Undo.
        var firstMaterial = (await harness.Stock.GetMaterialsAsync())[0];
        var originalQty = firstMaterial.Quantity;
        await harness.Stock.AdjustQuantityAsync(firstMaterial.Id, originalQty + 99m);
        Assert.True(harness.UndoRedo.CanUndo);

        var restored = await harness.Backup.RestoreBackupAsync(backupPath);
        Assert.True(restored.IsSuccess);
        Assert.Equal(created.Value.MaterialsCount, restored.Value.MaterialsCount);
        Assert.Equal(created.Value.RepairOrdersCount, restored.Value.RepairOrdersCount);

        var afterRestore = await harness.Stock.GetMaterialByIdAsync(firstMaterial.Id);
        Assert.Equal(originalQty, afterRestore!.Quantity);
        Assert.False(harness.UndoRedo.CanUndo);
        Assert.False(harness.UndoRedo.CanRedo);
    }

    [Fact]
    public async Task ExportAnalyticsPdf_SupportsSelectiveSections_CategoryFilter_AndNonComparisonMode()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var periodEnd = new DateTime(2026, 6, 15);
        var periodStart = periodEnd.AddDays(-29);
        var firstCategoryId = (await harness.Dictionaries.GetCategoriesAsync())[0].Id;

        // 1. Жодного розділу не обрано -> помилка валідації
        var emptySelection = await harness.Export.ExportAnalyticsPdfAsync(
            periodStart,
            periodEnd,
            new AnalyticsPdfExportOptions(
                IncludeMaterialsTable: false,
                IncludeCategorySummary: false,
                IncludeDimensionBreakdown: false));
        Assert.True(emptySelection.IsFailure);
        Assert.Equal(ErrorCode.Validation, emptySelection.Error!.Code);

        // 2. Лише таблиця матеріалів без порівняння з фільтром категорії
        var materialsOnly = await harness.Export.ExportAnalyticsPdfAsync(
            periodStart,
            periodEnd,
            new AnalyticsPdfExportOptions(
                IncludeMaterialsTable: true,
                IncludeCategorySummary: false,
                IncludeDimensionBreakdown: false,
                CompareWithPrevious: false,
                CategoryId: firstCategoryId));
        Assert.True(materialsOnly.IsSuccess);
        AssertValidPdf(materialsOnly.Value);

        // 3. Лише деталізація за відповідальними з порівнянням
        var assigneesOnly = await harness.Export.ExportAnalyticsPdfAsync(
            periodStart,
            periodEnd,
            new AnalyticsPdfExportOptions(
                IncludeMaterialsTable: false,
                IncludeCategorySummary: false,
                IncludeDimensionBreakdown: true,
                ActiveDimension: AnalyticsExportDimension.Assignee,
                CompareWithPrevious: true));
        Assert.True(assigneesOnly.IsSuccess);
        AssertValidPdf(assigneesOnly.Value);
    }

    private static void AssertValidPdf(byte[] bytes)
    {
        Assert.True(bytes.Length > 1000, "PDF файл занадто малий.");
        var header = Encoding.ASCII.GetString(bytes, 0, 5);
        Assert.Equal("%PDF-", header);
    }
}

