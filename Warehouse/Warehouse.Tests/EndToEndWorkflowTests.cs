using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Enums;
using Xunit;

namespace Warehouse.Tests;

public sealed class EndToEndWorkflowTests
{
    [Fact]
    public async Task EnterpriseFullLifecycle_SetupImportAdjustUndoOrdersAnalyticsExportArchiveBackupRestore()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: false);
        await harness.ConfigureIsolatedBackupsAsync();
        var backupDir = harness.Settings.Current.BackupDirectory;

        // 1. Наповнення довідників (одиниці, категорії + сортування, техніка, відповідальні)
        var pcs = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Штука", "шт.", 0))).Value;
        var meter = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Метр", "м", 2))).Value;
        var cm = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Сантиметр", "см", 1, meter.Id, 0.01m))).Value;
        var liter = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Літр", "л", 2))).Value;
        var ml = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Мілілітр", "мл", 0, liter.Id, 0.001m))).Value;

        var catElectric = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Електрика", "#3B82F6"))).Value;
        var catFluids = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Технічні рідини", "#F59E0B"))).Value;
        Assert.True((await harness.Dictionaries.ReorderCategoriesAsync([catFluids.Id, catElectric.Id])).IsSuccess);

        var eqTractor = (await harness.Dictionaries.CreateEquipmentAsync(new SaveEquipmentRequest("Трактор МТЗ-82", "Цех №2"))).Value;
        var asgIvanov = (await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest("Іванов Петро Васильович", "Механік"))).Value;

        // 2. Імпорт початкового каталогу з Excel + ручне додавання матеріалу
        var xlsxPath = Path.Combine(harness.TempDirectory, "initial_stock.xlsx");
        CreateInitialImportWorkbook(xlsxPath);
        var importRes = await harness.ExcelImport.ExecuteExcelImportAsync(
            xlsxPath,
            new ExcelImportOptions(ExcelImportMode.AppendToExisting, MergeDuplicatesInCategory: true));
        Assert.True(importRes.IsSuccess, importRes.Error?.Message);
        Assert.Equal(2, importRes.Value.MaterialsImported);

        var oil = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Олива гідравлічна HLP-46", catFluids.Id, liter.Id, 20.00m))).Value;
        var cable = (await harness.Stock.GetMaterialsAsync()).Single(m => m.Name == "Кабель ПВС 3×2.5");
        var fuse = (await harness.Stock.GetMaterialsAsync()).Single(m => m.Name == "Запобіжник 16А");

        // 3. Коригування залишків + перенесення категорії + Undo / Redo
        Assert.True((await harness.Stock.AdjustQuantityAsync(oil.Id, 25.00m, "Надходження на склад")).IsSuccess);
        Assert.True((await harness.Stock.AdjustQuantityByDeltaAsync(oil.Id, -3.00m, "Інвентаризація")).IsSuccess);
        Assert.Equal(22.00m, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);

        // Undo повертає 25.00, Redo повертає 22.00
        Assert.True((await harness.UndoRedo.UndoAsync()).IsSuccess);
        Assert.Equal(25.00m, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);
        Assert.True((await harness.UndoRedo.RedoAsync()).IsSuccess);
        Assert.Equal(22.00m, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);

        // Перенесення матеріалу в іншу категорію + Undo
        Assert.True((await harness.Stock.MoveMaterialsToCategoryAsync([fuse.Id], catElectric.Id)).IsSuccess);
        Assert.Equal(catElectric.Id, (await harness.Stock.GetMaterialByIdAsync(fuse.Id))!.CategoryId);

        // 4. Створення й закриття відомості в попередньому періоді (2026-05-10)
        var order1Number = await harness.RepairOrders.GenerateNextOrderNumberAsync();
        var order1 = (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            order1Number,
            asgIvanov.Id,
            eqTractor.Id,
            "ТО гідросистеми (попередній період)",
            [
                new RepairOrderItemRequest(oil.Id, liter.Id, 4.00m),
                new RepairOrderItemRequest(cable.Id, cm.Id, 200m) // 2.00 м
            ]))).Value;

        Assert.True((await harness.RepairOrders.CheckShortagesAsync(order1.Id)).Value.IsSufficient);
        var closed1 = await harness.RepairOrders.CloseOrderAsync(order1.Id);
        Assert.True(closed1.IsSuccess);

        // Зсуваємо час у поточний період (2026-06-05)
        harness.Time.Set(new DateTimeOffset(2026, 6, 5, 14, 30, 0, TimeSpan.Zero));

        var order2Number = await harness.RepairOrders.GenerateNextOrderNumberAsync();
        var order2 = (await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            order2Number,
            asgIvanov.Id,
            eqTractor.Id,
            "Заміна електропроводки та долив оливи",
            [
                new RepairOrderItemRequest(oil.Id, ml.Id, 2500m),  // 2.50 л
                new RepairOrderItemRequest(cable.Id, cm.Id, 350m), // 3.50 м
                new RepairOrderItemRequest(fuse.Id, pcs.Id, 3m)
            ]))).Value;

        var closed2 = await harness.RepairOrders.CloseOrderAsync(order2.Id);
        Assert.True(closed2.IsSuccess);

        var oilBalanceExpected = 22.00m - 4.00m - 2.50m;    // 15.50 л
        var cableBalanceExpected = 50.00m - 2.00m - 3.50m;  // 44.50 м
        var fuseBalanceExpected = 30m - 3m;                 // 27 шт.
        Assert.Equal(oilBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);
        Assert.Equal(cableBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(cable.Id))!.Quantity);
        Assert.Equal(fuseBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(fuse.Id))!.Quantity);

        // 5. Перевірка StockTransactions (усі 6 типів операцій!) та аналітики
        var allTxs = await harness.Analytics.GetStockTransactionsAsync();
        var txTypes = allTxs.Select(t => t.OperationType).ToHashSet();
        Assert.Contains(StockOperationType.InitialBalance, txTypes);
        Assert.Contains(StockOperationType.Replenishment, txTypes);
        Assert.Contains(StockOperationType.ManualAdjustment, txTypes);
        Assert.Contains(StockOperationType.UndoRevert, txTypes);
        Assert.Contains(StockOperationType.RedoReapply, txTypes);
        Assert.Contains(StockOperationType.RepairWriteOff, txTypes);

        // Аналітика за 30 днів: 2026-05-17 .. 2026-06-15 (поточний = order2; попередній 2026-04-17 .. 2026-05-16 = order1)
        var periodStart = new DateTime(2026, 5, 17);
        var periodEnd = new DateTime(2026, 6, 15);
        var analyticsBefore = (await harness.Analytics.GetConsumptionAnalyticsAsync(periodStart, periodEnd)).Value;
        Assert.Equal(1, analyticsBefore.Summary.CurrentOrderCount);
        Assert.Equal(1, analyticsBefore.Summary.PreviousOrderCount);
        Assert.Equal(2.50m, analyticsBefore.Materials.Single(m => m.MaterialId == oil.Id).CurrentQuantity);
        Assert.Equal(4.00m, analyticsBefore.Materials.Single(m => m.MaterialId == oil.Id).PreviousQuantity);

        // 6. Експорт PDF та XLSX на диск із перевіркою валідності
        var exportDir = Path.Combine(harness.TempDirectory, "E2E_Exports");
        var stockPdfPath = Path.Combine(exportDir, "stock.pdf");
        var stockXlsxPath = Path.Combine(exportDir, "stock.xlsx");
        var orderPdfPath = Path.Combine(exportDir, "order2.pdf");
        var orderXlsxPath = Path.Combine(exportDir, "order2.xlsx");
        var analyticsPdfPath = Path.Combine(exportDir, "analytics.pdf");
        var analyticsXlsxPath = Path.Combine(exportDir, "analytics.xlsx");

        Assert.True((await harness.Export.ExportStockPdfAsync(stockPdfPath)).IsSuccess);
        Assert.True((await harness.Export.ExportStockExcelAsync(stockXlsxPath)).IsSuccess);
        Assert.True((await harness.Export.ExportRepairOrderPdfAsync(order2.Id, orderPdfPath)).IsSuccess);
        Assert.True((await harness.Export.ExportRepairOrderExcelAsync(order2.Id, orderXlsxPath)).IsSuccess);
        Assert.True((await harness.Export.ExportAnalyticsPdfAsync(periodStart, periodEnd, analyticsPdfPath)).IsSuccess);
        Assert.True((await harness.Export.ExportAnalyticsExcelAsync(periodStart, periodEnd, analyticsXlsxPath)).IsSuccess);

        foreach (var pdf in new[] { stockPdfPath, orderPdfPath, analyticsPdfPath })
        {
            var bytes = await File.ReadAllBytesAsync(pdf);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        }
        using (var wb = new XLWorkbook(analyticsXlsxPath))
        {
            Assert.Equal(5, wb.Worksheets.Count);
        }

        // 7. Перенесення в архів -> Вивантаження й очищення в JSON
        var range = new ArchiveOrdersRangeRequest(ClosedFrom: null, ClosedTo: periodEnd, IncludeAlreadyArchived: true);
        var moved = await harness.RepairOrderArchive.MoveToArchiveAsync(range);
        Assert.True(moved.IsSuccess);
        Assert.Equal(2, moved.Value.MovedCount);

        var archiveJsonPath = Path.Combine(harness.TempDirectory, "e2e_archive.json");
        var purged = await harness.RepairOrderArchive.ExportAndPurgeAsync(range, archiveJsonPath, backupDir);
        Assert.True(purged.IsSuccess);
        Assert.Equal(2, purged.Value.ExportedOrdersCount);
        Assert.True(File.Exists(purged.Value.SafetyBackupFilePath));
        Assert.Empty(await harness.RepairOrders.GetOrdersAsync());
        Assert.Equal(oilBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);

        // 8. Повторний імпорт JSON-архіву (без повторного списання залишків + збіг аналітики)
        var previewImport = await harness.RepairOrderArchive.PreviewArchiveImportAsync(archiveJsonPath);
        Assert.True(previewImport.IsSuccess);
        Assert.Equal(2, previewImport.Value.NewOrdersCount);

        var reimported = await harness.RepairOrderArchive.ImportArchiveAsync(archiveJsonPath);
        Assert.True(reimported.IsSuccess);
        Assert.Equal(2, reimported.Value.ImportedOrdersCount);
        Assert.Equal(oilBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);

        var analyticsAfterReimport = (await harness.Analytics.GetConsumptionAnalyticsAsync(periodStart, periodEnd)).Value;
        Assert.Equal(analyticsBefore.Summary.CurrentOrderCount, analyticsAfterReimport.Summary.CurrentOrderCount);
        Assert.Equal(analyticsBefore.Summary.PreviousOrderCount, analyticsAfterReimport.Summary.PreviousOrderCount);
        Assert.Equal(
            analyticsBefore.Materials.Single(m => m.MaterialId == oil.Id).CurrentQuantity,
            analyticsAfterReimport.Materials.Single(m => m.MaterialId == oil.Id).CurrentQuantity);

        // 9. ZIP-бекап -> навмисна мутація БД -> відновлення з pre_restore_* -> перевірка цілісності
        var fullBackupPath = Path.Combine(harness.TempDirectory, "e2e_full_backup.zip");
        var backupCreated = await harness.Backup.CreateBackupAsync(fullBackupPath);
        Assert.True(backupCreated.IsSuccess);

        // Псуємо залишки та наповнюємо Undo-стек
        Assert.True((await harness.Stock.AdjustQuantityAsync(oil.Id, 0m, "Помилкове обнулення")).IsSuccess);
        Assert.True((await harness.Stock.AdjustQuantityAsync(cable.Id, 1m, "Помилкова зміна")).IsSuccess);
        Assert.True(harness.UndoRedo.CanUndo);

        harness.Time.Advance(TimeSpan.FromMinutes(2));
        var restored = await harness.Backup.RestoreWithSafetyBackupAsync(fullBackupPath, backupDir);
        Assert.True(restored.IsSuccess);
        Assert.False(harness.UndoRedo.CanUndo);
        Assert.False(harness.UndoRedo.CanRedo);

        Assert.Equal(oilBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(oil.Id))!.Quantity);
        Assert.Equal(cableBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(cable.Id))!.Quantity);
        Assert.Equal(fuseBalanceExpected, (await harness.Stock.GetMaterialByIdAsync(fuse.Id))!.Quantity);
        Assert.Equal(2, (await harness.RepairOrders.GetOrdersAsync()).Count);

        var backupsList = await harness.Backup.ListBackupsAsync(backupDir);
        Assert.Contains(backupsList, b => b.FileName.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase));

        // Фінальна перевірка PRAGMA integrity_check та PRAGMA foreign_key_check
        await using var db = await harness.DbContextFactory.CreateDbContextAsync();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", (await cmd.ExecuteScalarAsync())?.ToString());

            cmd.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync(), "Виявлено порушення зовнішніх ключів після E2E відновлення.");
        }
    }

    private static void CreateInitialImportWorkbook(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Склад");

        ws.Cell(1, 1).Value = "№";
        ws.Cell(1, 2).Value = "Найменування";
        ws.Cell(1, 3).Value = "Од. вим.";
        ws.Cell(1, 4).Value = "Залишок";

        ws.Cell(2, 1).Value = 1;
        ws.Cell(2, 2).Value = "Імпортована електрика";
        ws.Cell(2, 2).Style.Font.Bold = true;

        ws.Cell(3, 2).Value = "Кабель ПВС 3×2.5";
        ws.Cell(3, 3).Value = "м";
        ws.Cell(3, 4).Value = 50;

        ws.Cell(4, 2).Value = "Запобіжник 16А";
        ws.Cell(4, 3).Value = "шт.";
        ws.Cell(4, 4).Value = 30;

        wb.SaveAs(path);
    }
}

