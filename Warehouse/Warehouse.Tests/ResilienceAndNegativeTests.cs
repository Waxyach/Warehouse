using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Xunit;

namespace Warehouse.Tests;

public sealed class ResilienceAndNegativeTests
{
    [Fact]
    public async Task BackupRestore_CorruptedEmptyIncompleteAndBrokenFkZips_FailSafelyWithoutDataLoss()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);
        await harness.ConfigureIsolatedBackupsAsync();

        // Фіксуємо початковий стан БД
        var initialMaterials = (await harness.Stock.GetMaterialsAsync()).ToDictionary(m => m.Id, m => m.Quantity);
        var initialOrdersCount = (await harness.RepairOrders.GetOrdersAsync()).Count;

        // Створюємо валідний еталонний бекап для подальших мутацій
        var validZip = Path.Combine(harness.TempDirectory, "valid.zip");
        Assert.True((await harness.Backup.CreateBackupAsync(validZip)).IsSuccess);

        // 1. Неіснуючий файл
        var missingRes = await harness.Backup.RestoreBackupAsync(Path.Combine(harness.TempDirectory, "does_not_exist.zip"));
        Assert.True(missingRes.IsFailure);
        Assert.Equal(ErrorCode.NotFound, missingRes.Error!.Code);

        // 2. Порожній 0-байтний файл
        var emptyFile = Path.Combine(harness.TempDirectory, "empty.zip");
        await File.WriteAllBytesAsync(emptyFile, []);
        var emptyFileRes = await harness.Backup.RestoreBackupAsync(emptyFile);
        Assert.True(emptyFileRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, emptyFileRes.Error!.Code);

        // 3. Випадкові не-ZIP байти
        var garbageFile = Path.Combine(harness.TempDirectory, "garbage.zip");
        await File.WriteAllTextAsync(garbageFile, "Це не ZIP-архів, а довільний текст!");
        var garbageRes = await harness.Backup.RestoreBackupAsync(garbageFile);
        Assert.True(garbageRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, garbageRes.Error!.Code);

        // 4. Порожній ZIP-архів (без CSV-файлів)
        var emptyZip = Path.Combine(harness.TempDirectory, "empty_archive.zip");
        using (var z = ZipFile.Open(emptyZip, ZipArchiveMode.Create)) { }
        var emptyZipRes = await harness.Backup.RestoreBackupAsync(emptyZip);
        Assert.True(emptyZipRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, emptyZipRes.Error!.Code);

        // 5. Неповний ZIP (відсутній materials.csv)
        var missingCsvZip = Path.Combine(harness.TempDirectory, "missing_materials.zip");
        CloneZipWithTransform(validZip, missingCsvZip, (name, _) =>
            string.Equals(name, "materials.csv", StringComparison.OrdinalIgnoreCase) ? (Skip: true, null) : (false, null));
        var missingCsvRes = await harness.Backup.RestoreBackupAsync(missingCsvZip);
        Assert.True(missingCsvRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, missingCsvRes.Error!.Code);

        // 6. Битий CSV (нечислове значення Quantity у materials.csv)
        var badCsvZip = Path.Combine(harness.TempDirectory, "bad_csv.zip");
        CloneZipWithTransform(validZip, badCsvZip, (name, content) =>
            string.Equals(name, "materials.csv", StringComparison.OrdinalIgnoreCase)
                ? (false, "Id,Name,Quantity,CategoryId,UnitId\n1,Тест,НЕ_ЧИСЛО,1,1\n")
                : (false, null));
        var badCsvRes = await harness.Backup.RestoreBackupAsync(badCsvZip);
        Assert.True(badCsvRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, badCsvRes.Error!.Code);

        // 7. Порушення CHECK-обмеження (від'ємний залишок у materials.csv)
        var negativeQtyZip = Path.Combine(harness.TempDirectory, "negative_qty.zip");
        CloneZipWithTransform(validZip, negativeQtyZip, (name, content) =>
            string.Equals(name, "materials.csv", StringComparison.OrdinalIgnoreCase)
                ? (false, "Id,Name,Quantity,CategoryId,UnitId\n1,Тест,-5.5,1,1\n")
                : (false, null));
        var negativeQtyRes = await harness.Backup.RestoreBackupAsync(negativeQtyZip);
        Assert.True(negativeQtyRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, negativeQtyRes.Error!.Code);

        // 8. Порушення FK (CategoryId = 99999 не існує)
        var brokenFkZip = Path.Combine(harness.TempDirectory, "broken_fk.zip");
        CloneZipWithTransform(validZip, brokenFkZip, (name, content) =>
            string.Equals(name, "materials.csv", StringComparison.OrdinalIgnoreCase)
                ? (false, "Id,Name,Quantity,CategoryId,UnitId\n1,Сирота,10,99999,1\n")
                : (false, null));
        var brokenFkRes = await harness.Backup.RestoreBackupAsync(brokenFkZip);
        Assert.True(brokenFkRes.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, brokenFkRes.Error!.Code);

        // Перевіряємо, що після усіх 8 невдалих спроб БД повністю ціла та foreign_keys = ON
        var currentMaterials = (await harness.Stock.GetMaterialsAsync()).ToDictionary(m => m.Id, m => m.Quantity);
        Assert.Equal(initialMaterials, currentMaterials);
        Assert.Equal(initialOrdersCount, (await harness.RepairOrders.GetOrdersAsync()).Count);

        await using var db = await harness.DbContextFactory.CreateDbContextAsync();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var fkCmd = conn.CreateCommand();
        fkCmd.CommandText = "PRAGMA foreign_keys;";
        Assert.Equal(1L, Convert.ToInt64(await fkCmd.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task BackupRestore_MissingOrCorruptedManifestJson_ReturnsBackupInvalidWithoutDataLoss()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);
        await harness.ConfigureIsolatedBackupsAsync();

        var validZip = Path.Combine(harness.TempDirectory, "valid_manifest_src.zip");
        Assert.True((await harness.Backup.CreateBackupAsync(validZip)).IsSuccess);

        // Змінюємо залишок у поточній БД, щоб перевірити, чи не буде він затертий при невдалому відновленні
        var firstMat = (await harness.Stock.GetMaterialsAsync()).First();
        var modifiedQty = firstMat.Quantity + 77m;
        Assert.True((await harness.Stock.AdjustQuantityAsync(firstMat.Id, modifiedQty)).IsSuccess);

        // Варіант А: ZIP без manifest.json
        var noManifestZip = Path.Combine(harness.TempDirectory, "no_manifest.zip");
        CloneZipWithTransform(validZip, noManifestZip, (name, _) =>
            string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase) ? (Skip: true, null) : (false, null));

        var noManifestRes = await harness.Backup.RestoreBackupAsync(noManifestZip);
        Assert.True(noManifestRes.IsFailure, "Бекап без manifest.json має відхилятися з ErrorCode.BackupInvalid.");
        Assert.Equal(ErrorCode.BackupInvalid, noManifestRes.Error!.Code);
        Assert.Equal(modifiedQty, (await harness.Stock.GetMaterialByIdAsync(firstMat.Id))!.Quantity);

        // Варіант Б: ZIP із пошкодженим manifest.json
        var badManifestZip = Path.Combine(harness.TempDirectory, "bad_manifest.zip");
        CloneZipWithTransform(validZip, badManifestZip, (name, _) =>
            string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase) ? (false, "{ invalid json !!!") : (false, null));

        var badManifestRes = await harness.Backup.RestoreBackupAsync(badManifestZip);
        Assert.True(badManifestRes.IsFailure, "Бекап із битим manifest.json має відхилятися з ErrorCode.BackupInvalid.");
        Assert.Equal(ErrorCode.BackupInvalid, badManifestRes.Error!.Code);
        Assert.Equal(modifiedQty, (await harness.Stock.GetMaterialByIdAsync(firstMat.Id))!.Quantity);
    }

    [Fact]
    public async Task SafetyBackups_PreRestorePreImportPreArchive_CreatedMarkedAndExemptFromRetention()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);
        await harness.ConfigureIsolatedBackupsAsync();
        var backupDir = harness.Settings.Current.BackupDirectory;

        // 1. pre_import_* через ExcelImport (режим Append)
        var xlsxPath = Path.Combine(harness.TempDirectory, "mini_import.xlsx");
        CreateMiniWorkbook(xlsxPath);
        var importRes = await harness.ExcelImport.ExecuteExcelImportAsync(
            xlsxPath,
            new ExcelImportOptions(ExcelImportMode.AppendToExisting));
        Assert.True(importRes.IsSuccess);
        Assert.StartsWith("pre_import_", Path.GetFileName(importRes.Value.SafetyBackupPath), StringComparison.OrdinalIgnoreCase);

        // 2. pre_archive_* через ExportAndPurgeAsync
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        var archivePath = Path.Combine(harness.TempDirectory, "orders_archive.json");
        var purgeRes = await harness.RepairOrderArchive.ExportAndPurgeAsync(
            new ArchiveOrdersRangeRequest(ClosedFrom: null, ClosedTo: new DateTime(2026, 6, 30), IncludeAlreadyArchived: true),
            archivePath,
            backupDir);
        Assert.True(purgeRes.IsSuccess);
        Assert.StartsWith("pre_archive_", Path.GetFileName(purgeRes.Value.SafetyBackupFilePath), StringComparison.OrdinalIgnoreCase);

        // 3. pre_restore_* через RestoreWithSafetyBackupAsync
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        var restoreRes = await harness.Backup.RestoreWithSafetyBackupAsync(importRes.Value.SafetyBackupPath, backupDir);
        Assert.True(restoreRes.IsSuccess);

        // 4. Створюємо 3 регулярні копії з лімітом maxBackupsToKeep = 1 -> має лишитися 1 регулярна, але ВСІ 3 захисні (pre_*)!
        for (var i = 0; i < 3; i++)
        {
            harness.Time.Advance(TimeSpan.FromMinutes(1));
            var reg = await harness.Backup.CreateManagedBackupAsync(backupDir, "Warehouse_Backup", maxBackupsToKeep: 1);
            Assert.True(reg.IsSuccess);
        }

        var listed = await harness.Backup.ListBackupsAsync(backupDir);
        var regular = listed.Where(b => !b.IsSafetyBackup).ToList();
        var safety = listed.Where(b => b.IsSafetyBackup).ToList();

        Assert.Single(regular);
        Assert.Contains(safety, b => b.FileName.StartsWith("pre_import_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(safety, b => b.FileName.StartsWith("pre_archive_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(safety, b => b.FileName.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase));

        // 5. RestoreWithSafetyBackupAsync із битим ZIP не втрачає поточні дані БД
        var brokenZip = Path.Combine(harness.TempDirectory, "broken_for_safety.zip");
        await File.WriteAllTextAsync(brokenZip, "corrupted");
        var countBefore = (await harness.Stock.GetMaterialsAsync()).Count;

        harness.Time.Advance(TimeSpan.FromSeconds(5));
        var brokenRestore = await harness.Backup.RestoreWithSafetyBackupAsync(brokenZip, backupDir);
        Assert.True(brokenRestore.IsFailure);
        Assert.Equal(ErrorCode.BackupInvalid, brokenRestore.Error!.Code);
        Assert.Equal(countBefore, (await harness.Stock.GetMaterialsAsync()).Count);
    }

    [Fact]
    public async Task ArchiveJson_CorruptedEmptyMissingAndUnsupportedSchema_FailSafely()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);
        var initialOrdersCount = (await harness.RepairOrders.GetOrdersAsync()).Count;

        // 1. Неіснуючий файл
        var missingPath = Path.Combine(harness.TempDirectory, "missing_archive.json");
        Assert.Equal(ErrorCode.NotFound, (await harness.RepairOrderArchive.PreviewArchiveImportAsync(missingPath)).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, (await harness.RepairOrderArchive.ImportArchiveAsync(missingPath)).Error!.Code);

        // 2. Порожній, битий JSON, null, без Orders, непідтримувана версія схеми
        var invalidPayloads = new (string FileName, string Content)[]
        {
            ("empty.json", ""),
            ("malformed.json", "{ \"SchemaVersion\": 1, \"Orders\": [ broken "),
            ("null.json", "null"),
            ("empty_obj.json", "{}"),
            ("null_orders.json", "{\"SchemaVersion\": 1, \"ExportedAt\": \"2026-06-15T12:00:00\", \"Orders\": null}"),
            ("schema_v0.json", "{\"SchemaVersion\": 0, \"ExportedAt\": \"2026-06-15T12:00:00\", \"Orders\": []}"),
            ("schema_v99.json", "{\"SchemaVersion\": 99, \"ExportedAt\": \"2026-06-15T12:00:00\", \"Orders\": []}")
        };

        foreach (var (fileName, content) in invalidPayloads)
        {
            var path = Path.Combine(harness.TempDirectory, fileName);
            await File.WriteAllTextAsync(path, content, Encoding.UTF8);

            var preview = await harness.RepairOrderArchive.PreviewArchiveImportAsync(path);
            Assert.True(preview.IsFailure, $"Preview мав провалитися для {fileName}");
            Assert.Equal(ErrorCode.BackupInvalid, preview.Error!.Code);

            var import = await harness.RepairOrderArchive.ImportArchiveAsync(path);
            Assert.True(import.IsFailure, $"Import мав провалитися для {fileName}");
            Assert.Equal(ErrorCode.BackupInvalid, import.Error!.Code);
        }

        Assert.Equal(initialOrdersCount, (await harness.RepairOrders.GetOrdersAsync()).Count);
    }

    [Fact]
    public async Task ExcelImport_CorruptedEmptyHeaderlessAndInvalidXlsm_FailSafely()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);
        await harness.ConfigureIsolatedBackupsAsync();
        var initialMaterialsCount = (await harness.Stock.GetMaterialsAsync()).Count;

        // 1. Неіснуючий файл
        var missingRes = await harness.ExcelImport.PreviewExcelImportAsync(Path.Combine(harness.TempDirectory, "nope.xlsx"));
        Assert.True(missingRes.IsFailure);
        Assert.Equal(ErrorCode.NotFound, missingRes.Error!.Code);

        // 2. Порожній .xlsx
        var emptyXlsx = Path.Combine(harness.TempDirectory, "empty.xlsx");
        await File.WriteAllBytesAsync(emptyXlsx, []);
        Assert.Equal(ErrorCode.Validation, (await harness.ExcelImport.PreviewExcelImportAsync(emptyXlsx)).Error!.Code);

        // 3. Випадкові байти .xlsx та битий .xlsm
        var junkXlsx = Path.Combine(harness.TempDirectory, "junk.xlsx");
        await File.WriteAllTextAsync(junkXlsx, "NOT AN EXCEL FILE");
        Assert.Equal(ErrorCode.Validation, (await harness.ExcelImport.PreviewExcelImportAsync(junkXlsx)).Error!.Code);

        var junkXlsm = Path.Combine(harness.TempDirectory, "junk.xlsm");
        await File.WriteAllBytesAsync(junkXlsm, [0x50, 0x4B, 0x03, 0x04, 0x00, 0xFF]);
        Assert.Equal(ErrorCode.Validation, (await harness.ExcelImport.ExecuteExcelImportAsync(junkXlsm, new ExcelImportOptions())).Error!.Code);

        // 4. Валідний .xlsx без шапки («Наименование», «Ед», «Остатки»)
        var headerlessXlsx = Path.Combine(harness.TempDirectory, "headerless.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Аркуш1");
            ws.Cell(1, 1).Value = "Просто текст";
            ws.Cell(1, 2).Value = "Без колонок";
            wb.SaveAs(headerlessXlsx);
        }
        Assert.Equal(ErrorCode.Validation, (await harness.ExcelImport.PreviewExcelImportAsync(headerlessXlsx)).Error!.Code);

        // 5. Валідний .xlsx лише з шапкою (0 категорій, 0 матеріалів) -> Execute повертає Validation
        var headersOnlyXlsx = Path.Combine(harness.TempDirectory, "headers_only.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Склад");
            ws.Cell(1, 1).Value = "№";
            ws.Cell(1, 2).Value = "Найменування";
            ws.Cell(1, 3).Value = "Од. вим.";
            ws.Cell(1, 4).Value = "Залишок";
            wb.SaveAs(headersOnlyXlsx);
        }
        var execEmpty = await harness.ExcelImport.ExecuteExcelImportAsync(headersOnlyXlsx, new ExcelImportOptions());
        Assert.True(execEmpty.IsFailure);
        Assert.Equal(ErrorCode.Validation, execEmpty.Error!.Code);

        Assert.Equal(initialMaterialsCount, (await harness.Stock.GetMaterialsAsync()).Count);
    }

    [Fact]
    public async Task IntegrityAndBusinessRules_DictionariesOrdersAndUndoConflicts_Rejected()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var categories = await harness.Dictionaries.GetCategoriesAsync();
        var units = await harness.Dictionaries.GetUnitsAsync();
        var materials = await harness.Stock.GetMaterialsAsync();
        var assignees = await harness.Dictionaries.GetAssigneesAsync();
        var equipment = await harness.Dictionaries.GetEquipmentAsync();

        // 1. Неіснуючі ID у довідниках та складі -> NotFound
        Assert.Equal(ErrorCode.NotFound, (await harness.Dictionaries.DeleteCategoryAsync(99999)).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, (await harness.Dictionaries.DeleteUnitAsync(99999)).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, (await harness.Dictionaries.DeleteEquipmentAsync(99999)).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, (await harness.Dictionaries.DeleteAssigneeAsync(99999)).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, (await harness.Stock.DeleteMaterialAsync(99999)).Error!.Code);

        // 2. Видалення матеріалу, що використовується у відомості -> InUse
        var usedCable = materials.Single(m => m.Name.Contains("Кабель"));
        Assert.False((await harness.Stock.CanDeleteMaterialAsync(usedCable.Id)).CanDelete);
        Assert.Equal(ErrorCode.InUse, (await harness.Stock.DeleteMaterialAsync(usedCable.Id)).Error!.Code);

        // 3. Видалення одиниці, яка використовується ЛИШЕ у RepairOrderItems (см) -> InUse
        var cm = units.Single(u => u.ShortName == "см");
        Assert.False((await harness.Dictionaries.CanDeleteUnitAsync(cm.Id)).CanDelete);
        Assert.Equal(ErrorCode.InUse, (await harness.Dictionaries.DeleteUnitAsync(cm.Id)).Error!.Code);

        // 4. Закриття порожньої відомості -> EmptyOrder; повторне закриття закритої -> OrderAlreadyClosed
        var emptyDraft = (await harness.RepairOrders.CreateDraftAsync(
            new SaveRepairOrderRequest("РВ-EMPTY-01", assignees[0].Id, null, "Порожня", []))).Value;
        Assert.Equal(ErrorCode.EmptyOrder, (await harness.RepairOrders.CloseOrderAsync(emptyDraft.Id)).Error!.Code);

        var closedOrder = (await harness.RepairOrders.GetOrdersAsync(
            new RepairOrderFilter(Status: Warehouse.Core.Domain.Enums.RepairOrderStatus.Closed))).First();
        Assert.Equal(ErrorCode.OrderAlreadyClosed, (await harness.RepairOrders.CloseOrderAsync(closedOrder.Id)).Error!.Code);

        // 5. Несумісна одиниця та нульова/від'ємна кількість у відомості
        var pcs = units.Single(u => u.ShortName == "шт.");
        var badUnitOrder = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-BAD-UNIT", assignees[0].Id, null, null,
            [new RepairOrderItemRequest(usedCable.Id, pcs.Id, 2m)]));
        Assert.Equal(ErrorCode.IncompatibleUnit, badUnitOrder.Error!.Code);

        var zeroQtyOrder = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-ZERO-QTY", assignees[0].Id, null, null,
            [new RepairOrderItemRequest(usedCable.Id, usedCable.UnitId, 0m)]));
        Assert.Equal(ErrorCode.Validation, zeroQtyOrder.Error!.Code);

        // 6. Порожній стек Undo/Redo -> Validation
        harness.UndoRedo.Clear();
        Assert.Equal(ErrorCode.Validation, (await harness.UndoRedo.UndoAsync()).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.UndoRedo.RedoAsync()).Error!.Code);

        // 7. UndoConflict: після зміни одиниці, після видалення матеріалу, після зовнішньої зміни категорії
        var freeMat = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Матеріал для UndoConflict", categories[0].Id, units.Single(u => u.ShortName == "м").Id, 5m))).Value;
        Assert.True((await harness.Stock.AdjustQuantityAsync(freeMat.Id, 10m)).IsSuccess);
        Assert.True((await harness.Stock.UpdateMaterialAsync(freeMat.Id, new UpdateMaterialRequest(freeMat.Name, freeMat.CategoryId, cm.Id))).IsSuccess);
        Assert.Equal(ErrorCode.UndoConflict, (await harness.UndoRedo.UndoAsync()).Error!.Code);

        harness.UndoRedo.Clear();
        Assert.True((await harness.Stock.AdjustQuantityAsync(freeMat.Id, 500m)).IsSuccess);
        Assert.True((await harness.Stock.DeleteMaterialAsync(freeMat.Id)).IsSuccess);
        Assert.Equal(ErrorCode.UndoConflict, (await harness.UndoRedo.UndoAsync()).Error!.Code);

        // UndoConflict для перенесення категорії (цільову категорію видалено)
        harness.UndoRedo.Clear();
        var tempCat = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Тимчасова для Undo", "#8B5CF6"))).Value;
        var moveMat = (await harness.Stock.CreateMaterialAsync(
            new CreateMaterialRequest("Матеріал для MoveUndoConflict", tempCat.Id, pcs.Id, 1m))).Value;
        Assert.True((await harness.Stock.MoveMaterialsToCategoryAsync([moveMat.Id], categories[0].Id)).IsSuccess);
        Assert.True((await harness.Dictionaries.DeleteCategoryAsync(tempCat.Id)).IsSuccess);
        Assert.Equal(ErrorCode.UndoConflict, (await harness.UndoRedo.UndoAsync()).Error!.Code);
    }

    [Fact]
    public async Task MeasurementUnit_ReparentingIntermediateUnit_ShouldNotBreakOrderItemCompatibility()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        // Ланцюг: км -> м -> см
        var km = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Кілометр", "км", 3))).Value;
        var m = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Метр", "м", 2, km.Id, 0.001m))).Value;
        var cm = (await harness.Dictionaries.CreateUnitAsync(new SaveMeasurementUnitRequest("Сантиметр", "см", 1, m.Id, 0.01m))).Value;
        var cat = (await harness.Dictionaries.CreateCategoryAsync(new SaveCategoryRequest("Кабелі", "#3B82F6"))).Value;
        var asg = (await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest("Бригада А"))).Value;

        // Матеріал у км, а позиція ремонтної відомості у см (обидві сумісні через проміжний м)
        var mat = (await harness.Stock.CreateMaterialAsync(new CreateMaterialRequest("Кабель магістральний", cat.Id, km.Id, 2m))).Value;
        var order = await harness.RepairOrders.CreateDraftAsync(new SaveRepairOrderRequest(
            "РВ-SUBTREE-01", asg.Id, null, "Тест піддерева одиниць",
            [new RepairOrderItemRequest(mat.Id, cm.Id, 500m)]));
        Assert.True(order.IsSuccess);

        // Спроба відірвати проміжний «м» від «км» (зробити «м» базовою одиницею):
        // це робить «см» (у відомості) несумісною з «км» (у матеріалі), тому має бути заблоковано!
        var reparent = await harness.Dictionaries.UpdateUnitAsync(
            m.Id,
            new SaveMeasurementUnitRequest("Метр", "м", 2, BaseUnitId: null, FactorToBase: 1m));

        Assert.True(reparent.IsFailure, "Відрив проміжної одиниці виміру порушує сумісність дочірньої одиниці в існуючій відомості.");
        Assert.Equal(ErrorCode.IncompatibleUnit, reparent.Error!.Code);
    }

    private static void CloneZipWithTransform(
        string sourceZip,
        string destinationZip,
        Func<string, string, (bool Skip, string? ReplacementContent)> transform)
    {
        using var srcFs = File.OpenRead(sourceZip);
        using var srcArchive = new ZipArchive(srcFs, ZipArchiveMode.Read);
        using var dstFs = File.Create(destinationZip);
        using var dstArchive = new ZipArchive(dstFs, ZipArchiveMode.Create);

        foreach (var entry in srcArchive.Entries)
        {
            string originalText;
            using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                originalText = sr.ReadToEnd();
            }

            var (skip, replacement) = transform(entry.FullName, originalText);
            if (skip)
            {
                continue;
            }

            var target = dstArchive.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            using var sw = new StreamWriter(target.Open(), new UTF8Encoding(false));
            sw.Write(replacement ?? originalText);
        }
    }

    private static void CreateMiniWorkbook(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Склад");
        ws.Cell(1, 1).Value = "№";
        ws.Cell(1, 2).Value = "Найменування";
        ws.Cell(1, 3).Value = "Од. вим.";
        ws.Cell(1, 4).Value = "Залишок";

        ws.Cell(2, 1).Value = 1;
        ws.Cell(2, 2).Value = "Імпортована група";
        ws.Cell(2, 2).Style.Font.Bold = true;

        ws.Cell(3, 2).Value = "Запобіжник 10А";
        ws.Cell(3, 3).Value = "шт.";
        ws.Cell(3, 4).Value = 15;
        wb.SaveAs(path);
    }
}

