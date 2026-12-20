using System.Collections.Specialized;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Enums;
using Warehouse.Helpers;
using Xunit;

namespace Warehouse.Tests;

public sealed class ServicesDeepCoverageTests
{
    [Fact]
    public async Task DatabaseInitializer_UpgradesFullLegacySchema_CreatesIndexAndEnablesWalAndForeignKeys()
    {
        using var harness = new TestHarness();

        // Створюємо реалістичну стару схему БД (без колонки IsArchived та без індексу IX_RepairOrders_Status_IsArchived_ClosedAt)
        await using (var conn = new SqliteConnection($"Data Source={harness.DatabasePath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                CREATE TABLE MeasurementUnits (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    ShortName TEXT NOT NULL,
                    DecimalPlaces INTEGER NOT NULL,
                    BaseUnitId INTEGER NULL,
                    FactorToBase TEXT NOT NULL
                );
                CREATE TABLE Categories (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    ColorHex TEXT NOT NULL,
                    SortOrder INTEGER NOT NULL
                );
                CREATE TABLE Assignees (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Notes TEXT NULL
                );
                CREATE TABLE Equipment (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Notes TEXT NULL
                );
                CREATE TABLE Materials (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Quantity TEXT NOT NULL,
                    CategoryId INTEGER NOT NULL,
                    UnitId INTEGER NOT NULL
                );
                CREATE TABLE RepairOrders (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderNumber TEXT NOT NULL,
                    Status INTEGER NOT NULL,
                    AssigneeId INTEGER NULL,
                    EquipmentId INTEGER NULL,
                    Description TEXT NULL,
                    CreatedAt TEXT NOT NULL,
                    ClosedAt TEXT NULL
                );
                CREATE TABLE RepairOrderItems (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RepairOrderId INTEGER NOT NULL,
                    MaterialId INTEGER NOT NULL,
                    UnitId INTEGER NOT NULL,
                    Quantity TEXT NOT NULL
                );
                CREATE TABLE StockTransactions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    MaterialId INTEGER NOT NULL,
                    DeltaQuantity TEXT NOT NULL,
                    BalanceAfter TEXT NOT NULL,
                    UnitShortName TEXT NOT NULL,
                    OperationType INTEGER NOT NULL,
                    RepairOrderId INTEGER NULL,
                    Comment TEXT NULL,
                    CreatedAt TEXT NOT NULL
                );
                INSERT INTO Assignees (Name) VALUES ('Петренко П.П.');
                INSERT INTO RepairOrders (OrderNumber, Status, AssigneeId, CreatedAt, ClosedAt)
                VALUES ('РВ-LEGACY-0001', 1, 1, '2025-05-01 09:00:00', '2025-05-02 15:00:00');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Запускаємо ініціалізацію двічі (перевірка міграції та ідемпотентності)
        await harness.InitializeAsync(seed: false);
        await harness.InitializeAsync(seed: false);

        await using var db = await harness.DbContextFactory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        var dbConn = db.Database.GetDbConnection();

        // 1. Колонка IsArchived додана зі значенням 0
        await using (var cmd = dbConn.CreateCommand())
        {
            cmd.CommandText = "SELECT IsArchived FROM RepairOrders WHERE OrderNumber = 'РВ-LEGACY-0001';";
            Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }

        // 2. Індекс IX_RepairOrders_Status_IsArchived_ClosedAt створено
        await using (var cmd = dbConn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_RepairOrders_Status_IsArchived_ClosedAt';";
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }

        // 3. Перевіряємо активні PRAGMA з SqlitePragmaInterceptor
        await using (var cmd = dbConn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

            cmd.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", (await cmd.ExecuteScalarAsync())?.ToString(), ignoreCase: true);

            cmd.CommandText = "PRAGMA busy_timeout;";
            Assert.Equal(5000L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task SettingsService_CorruptedEmptyNullAndInvalidValues_FallsBackAndTrimsUndoStack()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var settingsPath = harness.Settings.SettingsFilePath;

        // 1. Відсутній файл -> значення за замовчуванням
        if (File.Exists(settingsPath))
        {
            File.Delete(settingsPath);
        }
        var fromMissing = await harness.Settings.LoadAsync();
        Assert.Equal("РВ", fromMissing.RepairOrderNumberPrefix);
        Assert.Equal(50, fromMissing.UndoStackDepth);

        // 2. Пошкоджений JSON -> повернення до значень за замовчуванням.
        await File.WriteAllTextAsync(settingsPath, "{ \"UndoStackDepth\": broken ");
        var fromCorrupted = await harness.Settings.LoadAsync();
        Assert.Equal("РВ", fromCorrupted.RepairOrderNumberPrefix);
        Assert.Equal(50, fromCorrupted.UndoStackDepth);

        // 3. Порожній файл і "null" -> значення за замовчуванням.
        await File.WriteAllTextAsync(settingsPath, string.Empty);
        Assert.Equal(50, (await harness.Settings.LoadAsync()).UndoStackDepth);

        await File.WriteAllTextAsync(settingsPath, "null");
        Assert.Equal(50, (await harness.Settings.LoadAsync()).UndoStackDepth);

        // 4. Невалідні enum-значення, вихід за межі та наддовгий префікс
        await File.WriteAllTextAsync(
            settingsPath,
            """
            {
              "BackupDirectory": "   ",
              "AutoBackupMode": 999,
              "AutoBackupIntervalDays": -10,
              "MaxBackupCount": 500,
              "RepairOrderNumberPrefix": "  ДУЖЕДОВГИЙПРЕФІКС123  ",
              "UndoStackDepth": 1,
              "DefaultStatisticsPeriod": 777
            }
            """);
        var sanitized = await harness.Settings.LoadAsync();
        Assert.Equal(AutoBackupMode.OnStartup, sanitized.AutoBackupMode);
        Assert.Equal(DefaultAnalyticsPeriod.Month, sanitized.DefaultStatisticsPeriod);
        Assert.Equal(1, sanitized.AutoBackupIntervalDays);
        Assert.Equal(100, sanitized.MaxBackupCount);
        Assert.Equal(5, sanitized.UndoStackDepth);
        Assert.Equal(10, sanitized.RepairOrderNumberPrefix.Length);
        Assert.False(string.IsNullOrWhiteSpace(sanitized.BackupDirectory));

        // 5. Подія SettingsChanged + динамічне обрізання активного UndoStack
        var eventCount = 0;
        harness.Settings.SettingsChanged += (_, _) => eventCount++;

        await harness.Settings.SaveAsync(harness.Settings.Current with { UndoStackDepth = 20 });
        var mat = (await harness.Stock.GetMaterialsAsync()).First();
        for (var i = 1; i <= 12; i++)
        {
            Assert.True((await harness.Stock.AdjustQuantityAsync(mat.Id, mat.Quantity + i)).IsSuccess);
        }
        Assert.Equal(12, harness.UndoRedo.UndoCount);

        // Зменшуємо глибину стеку до 5 -> стек має миттєво обрізатися до 5
        await harness.Settings.SaveAsync(harness.Settings.Current with { UndoStackDepth = 5 });
        Assert.Equal(5, harness.UndoRedo.UndoCount);
        Assert.True(eventCount >= 2);
    }

    [Fact]
    public async Task ExcelImport_ComplexScenarios_XlsmDuplicatesFractionsNegativesAndReplaceProtection()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);
        await harness.ConfigureIsolatedBackupsAsync();

        // Створюємо .xlsm (додаємо xl/vbaProject.bin), аркуш не названий "Склад",
        // українська шапка, без нумерації категорій у колонці A, матеріал до першої категорії,
        // порожні/текстові/кома/від'ємні залишки, сумісні й несумісні дублікати в одній категорії
        var xlsmPath = Path.Combine(harness.TempDirectory, "ComplexWarehouse.xlsm");
        CreateComplexXlsmWorkbook(xlsmPath);

        var mergeOptions = new ExcelImportOptions(
            Mode: ExcelImportMode.ReplaceStock,
            MergeDuplicatesInCategory: true,
            UseAppColorPalette: true);

        var preview = await harness.ExcelImport.PreviewExcelImportAsync(xlsmPath, mergeOptions);
        Assert.True(preview.IsSuccess, preview.Error?.Message);
        Assert.Equal("Залишки_2026", preview.Value.WorksheetName);
        Assert.True(preview.Value.WarningsCount > 0);
        Assert.Contains(preview.Value.Categories, c => c.Name == "Без категорії");

        var exec = await harness.ExcelImport.ExecuteExcelImportAsync(xlsmPath, mergeOptions);
        Assert.True(exec.IsSuccess, exec.Error?.Message);

        var mats = await harness.Stock.GetMaterialsAsync();

        // Матеріал до першої категорії
        var orphan = mats.Single(m => m.Name == "Матеріал без категорії");
        Assert.Equal("Без категорії", orphan.CategoryName);
        Assert.Equal(4.25m, orphan.Quantity); // рядок "4,25" з десятковою комою

        // Порожній, нечисловий та від'ємний залишки -> 0
        Assert.Equal(0m, mats.Single(m => m.Name == "Порожній залишок").Quantity);
        Assert.Equal(0m, mats.Single(m => m.Name == "Текстовий залишок").Quantity);
        Assert.Equal(0m, mats.Single(m => m.Name == "Від'ємний залишок").Quantity);

        // Порожня одиниця -> шт., кастомна одиниця -> бухт.
        Assert.Equal("шт.", mats.Single(m => m.Name == "Без одиниці").UnitShortName);
        Assert.Equal("бухт.", mats.Single(m => m.Name == "Провід у бухтах").UnitShortName);

        // Сумування сумісних різних одиниць: 1 м + 50 см = 1.50 м
        var mergedCable = mats.Single(m => m.Name == "Кабель сумісний");
        Assert.Equal("м", mergedCable.UnitShortName);
        Assert.Equal(1.50m, mergedCable.Quantity);

        // Сумування шт. (2) + дробових шт. (1.5) -> підвищення до шт. (дроб.) = 3.50
        var mergedPcs = mats.Single(m => m.Name == "Фільтр дробовий");
        Assert.Equal("шт. (дроб.)", mergedPcs.UnitShortName);
        Assert.Equal(3.50m, mergedPcs.Quantity);

        // Несумісні дублікати в одній категорії (м та шт.) -> залишаються окремими з суфіксом (2)
        Assert.Contains(mats, m => m.Name == "Універсальний елемент" && m.UnitShortName == "м" && m.Quantity == 3m);
        Assert.Contains(mats, m => m.Name == "Універсальний елемент (2)" && m.UnitShortName == "шт." && m.Quantity == 5m);

        // AppendToExisting з колізією існуючої назви (у іншому регістрі кирилиці) -> додає суфікс
        var appendRes = await harness.ExcelImport.ExecuteExcelImportAsync(
            xlsmPath,
            new ExcelImportOptions(ExcelImportMode.AppendToExisting, MergeDuplicatesInCategory: true));
        Assert.True(appendRes.IsSuccess, appendRes.Error?.Message);
        var matsAfterAppend = await harness.Stock.GetMaterialsAsync();
        Assert.Contains(matsAfterAppend, m => m.Name == "Кабель сумісний (2)");

        // ReplaceStock: порожня чернетка без RepairOrderItems НЕ блокує ReplaceStock
        var asg = (await harness.Dictionaries.CreateAssigneeAsync(new SaveAssigneeRequest("Слюсар Тест"))).Value;
        var emptyDraft = (await harness.RepairOrders.CreateDraftAsync(
            new SaveRepairOrderRequest("РВ-EMPTY-DRAFT", asg.Id, null, null, []))).Value;
        Assert.True((await harness.ExcelImport.PreviewExcelImportAsync(xlsmPath, mergeOptions)).Value.CanReplaceStock);

        // Додаємо позицію у чернетку -> тепер ReplaceStock має блокуватися з ErrorCode.InUse
        var firstMat = (await harness.Stock.GetMaterialsAsync()).First();
        Assert.True((await harness.RepairOrders.UpdateDraftAsync(emptyDraft.Id, new SaveRepairOrderRequest(
            emptyDraft.OrderNumber, asg.Id, null, null,
            [new RepairOrderItemRequest(firstMat.Id, firstMat.UnitId, 1m)]))).IsSuccess);

        var blockedPreview = (await harness.ExcelImport.PreviewExcelImportAsync(xlsmPath, mergeOptions)).Value;
        Assert.False(blockedPreview.CanReplaceStock);
        var blockedExec = await harness.ExcelImport.ExecuteExcelImportAsync(xlsmPath, mergeOptions);
        Assert.Equal(ErrorCode.InUse, blockedExec.Error!.Code);
    }

    [Fact]
    public async Task RepairOrderArchive_ExternalImportEdgeCases_AndStockTransactionsPreserved()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: true);
        await harness.ConfigureIsolatedBackupsAsync();
        var backupDir = harness.Settings.Current.BackupDirectory;

        // 1. ExportAndPurgeAsync для діапазону без закритих відомостей -> Validation, без створення pre_archive_*
        var emptyRangeArchive = Path.Combine(harness.TempDirectory, "empty_range.json");
        var emptyPurge = await harness.RepairOrderArchive.ExportAndPurgeAsync(
            new ArchiveOrdersRangeRequest(ClosedFrom: new DateTime(2020, 1, 1), ClosedTo: new DateTime(2020, 12, 31)),
            emptyRangeArchive,
            backupDir);
        Assert.True(emptyPurge.IsFailure);
        Assert.Equal(ErrorCode.Validation, emptyPurge.Error!.Code);
        Assert.False(File.Exists(emptyRangeArchive));
        Assert.Empty(await harness.Backup.ListBackupsAsync(backupDir));

        // 2. Фіксуємо кількість StockTransactions (RepairWriteOff) до очищення
        var writeOffsBefore = await harness.Analytics.GetStockTransactionsAsync(
            new StockTransactionFilter(OperationType: StockOperationType.RepairWriteOff));
        Assert.NotEmpty(writeOffsBefore);

        // Вивантажуємо і очищуємо всі закриті відомості
        var archiveFile = Path.Combine(harness.TempDirectory, "full_archive.json");
        var purgeOk = await harness.RepairOrderArchive.ExportAndPurgeAsync(
            new ArchiveOrdersRangeRequest(ClosedFrom: null, ClosedTo: new DateTime(2026, 6, 30), IncludeAlreadyArchived: true),
            archiveFile,
            backupDir);
        Assert.True(purgeOk.IsSuccess);

        // Перевіряємо, що StockTransactions збереглися (RepairOrderId став null, записи не видалені!)
        var writeOffsAfter = await harness.Analytics.GetStockTransactionsAsync(
            new StockTransactionFilter(OperationType: StockOperationType.RepairWriteOff));
        Assert.Equal(writeOffsBefore.Count, writeOffsAfter.Count);
        Assert.All(writeOffsAfter, tx => Assert.Null(tx.RepairOrderId));

        // 3. Імпорт синтетичного зовнішнього JSON-архіву з крайніми випадками:
        // - відсутні AssigneeName та EquipmentName -> створюється «Архівний відповідальний»
        // - відсутні в БД базова ТА похідна одиниці («тонна» -> «центнер») -> обидві створюються зі зв'язком
        // - невалідний CategoryColorHex -> запасний колір #64748B
        // - позиція з Quantity <= 0 -> пропускається
        // - наддовгий номер (>50 символів) та опис (>1000) -> безпечно обрізаються
        var syntheticJsonPath = Path.Combine(harness.TempDirectory, "synthetic_archive.json");
        var longOrderNumber = "РВ-АРХІВ-" + new string('9', 60);
        var longDescription = new string('О', 1200);
        var syntheticJson = $$"""
            {
              "SchemaVersion": 1,
              "ExportedAt": "2026-06-01T10:00:00",
              "Orders": [
                {
                  "OrderNumber": "{{longOrderNumber}}",
                  "CreatedAt": "2026-03-10T08:00:00",
                  "ClosedAt": "2026-03-10T12:00:00",
                  "Description": "{{longDescription}}",
                  "AssigneeName": null,
                  "AssigneeNotes": null,
                  "EquipmentName": null,
                  "EquipmentNotes": null,
                  "Items": [
                    {
                      "MaterialName": "Металопрокат листовий 4 мм",
                      "CategoryName": "Архівний метал",
                      "CategoryColorHex": "NOT_A_HEX",
                      "Quantity": 2.5,
                      "ItemUnit": {
                        "Name": "Центнер",
                        "ShortName": "ц",
                        "DecimalPlaces": 2,
                        "FactorToBase": 0.1,
                        "BaseUnitName": "Тонна",
                        "BaseUnitShortName": "т",
                        "BaseUnitDecimalPlaces": 3
                      },
                      "MaterialUnit": {
                        "Name": "Тонна",
                        "ShortName": "т",
                        "DecimalPlaces": 3,
                        "FactorToBase": 1,
                        "BaseUnitName": null,
                        "BaseUnitShortName": null,
                        "BaseUnitDecimalPlaces": null
                      }
                    },
                    {
                      "MaterialName": "Нульовий рядок (має пропуститися)",
                      "CategoryName": "Архівний метал",
                      "CategoryColorHex": "#3B82F6",
                      "Quantity": 0,
                      "ItemUnit": { "Name": "Штука", "ShortName": "шт.", "DecimalPlaces": 0, "FactorToBase": 1 },
                      "MaterialUnit": null
                    }
                  ]
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(syntheticJsonPath, syntheticJson, Encoding.UTF8);

        var importRes = await harness.RepairOrderArchive.ImportArchiveAsync(syntheticJsonPath);
        Assert.True(importRes.IsSuccess, importRes.Error?.Message);
        Assert.Equal(1, importRes.Value.ImportedOrdersCount);
        Assert.Equal(1, importRes.Value.CreatedAssigneesCount); // Архівний відповідальний
        Assert.Equal(2, importRes.Value.CreatedUnitsCount);     // т + ц
        Assert.Equal(1, importRes.Value.CreatedCategoriesCount);
        Assert.Equal(1, importRes.Value.CreatedMaterialsCount);

        var importedOrder = (await harness.RepairOrders.GetOrdersAsync(
            new RepairOrderFilter(Status: RepairOrderStatus.Closed, IsArchived: true))).Single();
        Assert.Equal(50, importedOrder.OrderNumber.Length);
        Assert.Equal("Архівний відповідальний", importedOrder.AssigneeName);
        Assert.Equal(1, importedOrder.ItemCount); // Нульовий рядок пропущено

        var restoredCat = (await harness.Dictionaries.GetCategoriesAsync()).Single(c => c.Name == "Архівний метал");
        Assert.Equal("#64748B", restoredCat.ColorHex);

        var allUnits = await harness.Dictionaries.GetUnitsAsync();
        var ton = allUnits.Single(u => u.ShortName == "т");
        var centner = allUnits.Single(u => u.ShortName == "ц");
        Assert.Equal(ton.Id, centner.BaseUnitId);
        Assert.Equal(0.1m, centner.FactorToBase);
    }

    [Fact]
    public async Task ExportAndBackupStructure_ValidatesEmptyReportsFileOverloadsAndCsvIntegrity()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: false);
        await harness.ConfigureIsolatedBackupsAsync();

        // 1. Порожній склад -> валідні PDF та Excel
        var emptyPdf = await harness.Export.ExportStockPdfAsync();
        Assert.True(emptyPdf.IsSuccess);
        AssertValidPdf(emptyPdf.Value);

        var emptyXlsx = await harness.Export.ExportStockExcelAsync();
        Assert.True(emptyXlsx.IsSuccess);
        using (var wb = new XLWorkbook(new MemoryStream(emptyXlsx.Value)))
        {
            Assert.NotNull(wb.Worksheet("Залишки на складі"));
        }

        // 2. Помилки експорту: неіснуюча відомість, некоректний період, порожній шлях файлу
        Assert.Equal(ErrorCode.NotFound, (await harness.Export.ExportRepairOrderPdfAsync(9999)).Error!.Code);
        Assert.Equal(ErrorCode.NotFound, (await harness.Export.ExportRepairOrderExcelAsync(9999)).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Export.ExportAnalyticsExcelAsync(new DateTime(2026, 6, 15), new DateTime(2026, 6, 1))).Error!.Code);
        Assert.Equal(ErrorCode.Validation, (await harness.Export.ExportStockPdfAsync("   ")).Error!.Code);

        // 3. Наповнюємо даними і перевіряємо всі файлові перевантаження експорту з вкладеними теками
        await harness.InitializeAsync(seed: true);
        var exportDir = Path.Combine(harness.TempDirectory, "Nested", "Exports");
        var orderId = (await harness.RepairOrders.GetOrdersAsync()).First().Id;
        var pStart = new DateTime(2026, 5, 17);
        var pEnd = new DateTime(2026, 6, 15);

        var stockPdfFile = Path.Combine(exportDir, "stock.pdf");
        var stockXlsxFile = Path.Combine(exportDir, "stock.xlsx");
        var orderPdfFile = Path.Combine(exportDir, "order.pdf");
        var orderXlsxFile = Path.Combine(exportDir, "order.xlsx");
        var analyticsPdfFile = Path.Combine(exportDir, "analytics.pdf");
        var analyticsXlsxFile = Path.Combine(exportDir, "analytics.xlsx");

        Assert.True((await harness.Export.ExportStockPdfAsync(stockPdfFile)).IsSuccess);
        Assert.True((await harness.Export.ExportStockExcelAsync(stockXlsxFile)).IsSuccess);
        Assert.True((await harness.Export.ExportRepairOrderPdfAsync(orderId, orderPdfFile)).IsSuccess);
        Assert.True((await harness.Export.ExportRepairOrderExcelAsync(orderId, orderXlsxFile)).IsSuccess);
        Assert.True((await harness.Export.ExportAnalyticsPdfAsync(
            pStart, pEnd, analyticsPdfFile,
            new AnalyticsPdfExportOptions(ActiveDimension: AnalyticsExportDimension.Category))).IsSuccess);
        Assert.True((await harness.Export.ExportAnalyticsExcelAsync(pStart, pEnd, analyticsXlsxFile)).IsSuccess);

        AssertValidPdf(await File.ReadAllBytesAsync(stockPdfFile));
        AssertValidPdf(await File.ReadAllBytesAsync(orderPdfFile));
        AssertValidPdf(await File.ReadAllBytesAsync(analyticsPdfFile));
        Assert.True(new FileInfo(stockXlsxFile).Length > 1000);
        Assert.True(new FileInfo(orderXlsxFile).Length > 1000);
        Assert.True(new FileInfo(analyticsXlsxFile).Length > 1000);

        // 4. Перевірка структури ZIP-бекапу: 8 CSV + manifest.json, UTF-8 без BOM, збіг лічильників, зворотна сумісність без IsArchived
        var zipPath = Path.Combine(harness.TempDirectory, "structure_check.zip");
        var backupRes = await harness.Backup.CreateBackupAsync(zipPath);
        Assert.True(backupRes.IsSuccess);

        var expectedEntries = new[]
        {
            "measurement_units.csv", "categories.csv", "equipment.csv", "assignees.csv",
            "materials.csv", "repair_orders.csv", "repair_order_items.csv", "stock_transactions.csv",
            "manifest.json"
        };

        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var name in expectedEntries)
            {
                var entry = archive.GetEntry(name);
                Assert.NotNull(entry);
            }

            // Перевірка UTF-8 без BOM у materials.csv та кирилиці
            using (var ms = new MemoryStream())
            {
                archive.GetEntry("materials.csv")!.Open().CopyTo(ms);
                var rawBytes = ms.ToArray();
                Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
                    "CSV не повинен містити UTF-8 BOM.");
                var csvText = Encoding.UTF8.GetString(rawBytes);
                Assert.Contains("Кабель", csvText);
            }

            // Перевірка лічильників у manifest.json
            using var manifestStream = archive.GetEntry("manifest.json")!.Open();
            using var doc = await JsonDocument.ParseAsync(manifestStream);
            Assert.Equal(1, doc.RootElement.GetProperty("SchemaVersion").GetInt32());
            Assert.Equal(backupRes.Value.MaterialsCount, doc.RootElement.GetProperty("MaterialsCount").GetInt32());
            Assert.Equal(backupRes.Value.RepairOrdersCount, doc.RootElement.GetProperty("RepairOrdersCount").GetInt32());
        }

        // Зворотна сумісність: відновлення старого ZIP-бекапу без колонки IsArchived у repair_orders.csv
        var legacyCsvZip = Path.Combine(harness.TempDirectory, "legacy_no_isarchived.zip");
        using (var srcFs = File.OpenRead(zipPath))
        using (var srcZip = new ZipArchive(srcFs, ZipArchiveMode.Read))
        using (var dstFs = File.Create(legacyCsvZip))
        using (var dstZip = new ZipArchive(dstFs, ZipArchiveMode.Create))
        {
            foreach (var entry in srcZip.Entries)
            {
                var target = dstZip.CreateEntry(entry.FullName);
                using var s = entry.Open();
                using var d = target.Open();
                if (string.Equals(entry.FullName, "repair_orders.csv", StringComparison.OrdinalIgnoreCase))
                {
                    using var sr = new StreamReader(s, Encoding.UTF8);
                    var lines = sr.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
                    var strippedLines = lines.Select(line =>
                    {
                        var lastComma = line.LastIndexOf(',');
                        return lastComma > 0 ? line[..lastComma] : line;
                    });
                    using var sw = new StreamWriter(d, new UTF8Encoding(false));
                    sw.Write(string.Join("\n", strippedLines) + "\n");
                }
                else
                {
                    s.CopyTo(d);
                }
            }
        }

        var legacyRestore = await harness.Backup.RestoreBackupAsync(legacyCsvZip);
        Assert.True(legacyRestore.IsSuccess, legacyRestore.Error?.Message);
        Assert.All(await harness.RepairOrders.GetOrdersAsync(), o => Assert.False(o.IsArchived));
    }

    [Fact]
    public void BulkObservableCollection_ReplaceAll_ReplacesItemsAndRaisesSingleReset()
    {
        var collection = new BulkObservableCollection<int> { 1, 2, 3 };
        var collectionEvents = new List<NotifyCollectionChangedAction>();
        var changedProps = new List<string?>();

        collection.CollectionChanged += (_, e) => collectionEvents.Add(e.Action);
        ((System.ComponentModel.INotifyPropertyChanged)collection).PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        collection.ReplaceAll([10, 20, 30, 40]);

        Assert.Equal([10, 20, 30, 40], collection);
        var singleAction = Assert.Single(collectionEvents);
        Assert.Equal(NotifyCollectionChangedAction.Reset, singleAction);
        Assert.Contains("Count", changedProps);
        Assert.Contains("Item[]", changedProps);

        // Заміна на порожній набір
        collectionEvents.Clear();
        collection.ReplaceAll([]);
        Assert.Empty(collection);
        Assert.Single(collectionEvents, NotifyCollectionChangedAction.Reset);

        // Захист від реентрантності всередині обробника CollectionChanged
        collection.CollectionChanged += (_, _) => collection.ReplaceAll([99]);
        Assert.Throws<InvalidOperationException>(() => collection.ReplaceAll([5, 6]));
    }

    private static void AssertValidPdf(byte[] bytes)
    {
        Assert.True(bytes.Length > 800, "PDF файл занадто малий.");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        var tail = Encoding.ASCII.GetString(bytes, Math.Max(0, bytes.Length - 64), Math.Min(64, bytes.Length));
        Assert.Contains("%%EOF", tail);
    }

    private static void CreateComplexXlsmWorkbook(string path)
    {
        var tempXlsx = path + ".tmp.xlsx";
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Залишки_2026"); // Не «Склад» — має спрацювати пошук за заголовками колонок.
            ws.Cell(2, 1).Value = "Найменування";
            ws.Cell(2, 2).Value = "Од. вим.";
            ws.Cell(2, 3).Value = "Залишок";

            // Матеріал ДО першої категорії + десяткова кома в тексті
            ws.Cell(3, 1).Value = "Матеріал без категорії";
            ws.Cell(3, 2).Value = "м";
            ws.Cell(3, 3).Value = "4,25";

            // Категорія без нумерації у колонці A (визначення за Bold)
            ws.Cell(4, 1).Value = "Складні випадки";
            ws.Cell(4, 1).Style.Font.Bold = true;

            ws.Cell(5, 1).Value = "Порожній залишок";
            ws.Cell(5, 2).Value = "шт.";

            ws.Cell(6, 1).Value = "Текстовий залишок";
            ws.Cell(6, 2).Value = "шт.";
            ws.Cell(6, 3).Value = "немає";

            ws.Cell(7, 1).Value = "Від'ємний залишок";
            ws.Cell(7, 2).Value = "кг";
            ws.Cell(7, 3).Value = -12.5;

            ws.Cell(8, 1).Value = "Без одиниці";
            ws.Cell(8, 3).Value = 10;

            ws.Cell(9, 1).Value = "Провід у бухтах";
            ws.Cell(9, 2).Value = "бухт.";
            ws.Cell(9, 3).Value = 3;

            // Сумісні дублікати в різних одиницях (1 м + 50 см = 1.50 м)
            ws.Cell(10, 1).Value = "Кабель сумісний";
            ws.Cell(10, 2).Value = "м";
            ws.Cell(10, 3).Value = 1;

            ws.Cell(11, 1).Value = "Кабель сумісний";
            ws.Cell(11, 2).Value = "см";
            ws.Cell(11, 3).Value = 50;

            // Дублікат: ціла шт. (2) + дробова шт. (1.5) -> 3.50 шт. (дроб.)
            ws.Cell(12, 1).Value = "Фільтр дробовий";
            ws.Cell(12, 2).Value = "шт.";
            ws.Cell(12, 3).Value = 2;

            ws.Cell(13, 1).Value = "Фільтр дробовий";
            ws.Cell(13, 2).Value = "шт";
            ws.Cell(13, 3).Value = 1.5;

            // Несумісні дублікати в одній категорії (м та шт.)
            ws.Cell(14, 1).Value = "Універсальний елемент";
            ws.Cell(14, 2).Value = "м";
            ws.Cell(14, 3).Value = 3;

            ws.Cell(15, 1).Value = "Універсальний елемент";
            ws.Cell(15, 2).Value = "шт.";
            ws.Cell(15, 3).Value = 5;

            wb.SaveAs(tempXlsx);
        }

        // Імітуємо .xlsm шляхом додавання xl/vbaProject.bin у ZIP-пакет
        using (var srcFs = File.OpenRead(tempXlsx))
        using (var srcZip = new ZipArchive(srcFs, ZipArchiveMode.Read))
        using (var dstFs = File.Create(path))
        using (var dstZip = new ZipArchive(dstFs, ZipArchiveMode.Create))
        {
            foreach (var entry in srcZip.Entries)
            {
                var target = dstZip.CreateEntry(entry.FullName);
                using var s = entry.Open();
                using var d = target.Open();
                s.CopyTo(d);
            }

            var vba = dstZip.CreateEntry("xl/vbaProject.bin");
            using var vbaStream = vba.Open();
            vbaStream.Write([0xD0, 0xCF, 0x11, 0xE0]);
        }

        File.Delete(tempXlsx);
    }
}
