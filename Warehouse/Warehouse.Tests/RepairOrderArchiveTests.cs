using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Enums;
using Xunit;

namespace Warehouse.Tests;

public sealed class RepairOrderArchiveTests
{
    [Fact]
    public async Task DatabaseInitializer_UpgradesLegacyRepairOrdersTable_WithIsArchivedColumn()
    {
        using var harness = new TestHarness();

        // Створюємо «стару» таблицю RepairOrders без колонки IsArchived
        await using (var conn = new SqliteConnection($"Data Source={harness.DatabasePath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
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
                INSERT INTO RepairOrders (OrderNumber, Status, AssigneeId, CreatedAt, ClosedAt)
                VALUES ('РВ-2025-0001', 1, 1, '2025-01-10 10:00:00', '2025-01-11 12:00:00');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await harness.InitializeAsync(seed: false);

        await using (var conn = new SqliteConnection($"Data Source={harness.DatabasePath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT IsArchived FROM RepairOrders WHERE OrderNumber = 'РВ-2025-0001';";
            var val = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            Assert.Equal(0, val);
        }
    }

    [Fact]
    public async Task MoveToArchive_And_Unarchive_PreservesAnalyticsInclusion()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: true);

        var periodStart = new DateTime(2026, 4, 1);
        var periodEnd = new DateTime(2026, 6, 30);
        var beforeAnalyticsResult = await harness.Analytics.GetConsumptionAnalyticsAsync(periodStart, periodEnd);
        Assert.True(beforeAnalyticsResult.IsSuccess);
        var beforeAnalytics = beforeAnalyticsResult.Value;
        Assert.True(beforeAnalytics.Summary.CurrentOrderCount > 0);
        Assert.True(beforeAnalytics.Materials.Count > 0);

        // Переносимо всі закриті відомості в архів
        var range = new ArchiveOrdersRangeRequest(ClosedFrom: null, ClosedTo: new DateTime(2026, 6, 30));
        var count = await harness.RepairOrderArchive.CountArchivableOrdersAsync(range);
        Assert.Equal(3, count);

        var moveResult = await harness.RepairOrderArchive.MoveToArchiveAsync(range);
        Assert.True(moveResult.IsSuccess);
        Assert.Equal(3, moveResult.Value.MovedCount);

        // У вкладці «Закриті» (неархівні) — 0, у вкладці «Архів» — 3
        var closedNonArchived = await harness.RepairOrders.GetOrdersAsync(
            new RepairOrderFilter(Status: RepairOrderStatus.Closed, IsArchived: false));
        Assert.Empty(closedNonArchived);

        var archived = await harness.RepairOrders.GetOrdersAsync(
            new RepairOrderFilter(Status: RepairOrderStatus.Closed, IsArchived: true));
        Assert.Equal(3, archived.Count);
        Assert.All(archived, o => Assert.True(o.IsArchived));

        // Аналітика повинна й надалі враховувати архівні закриті відомості!
        var afterArchiveResult = await harness.Analytics.GetConsumptionAnalyticsAsync(periodStart, periodEnd);
        Assert.True(afterArchiveResult.IsSuccess);
        var afterArchiveAnalytics = afterArchiveResult.Value;
        Assert.Equal(beforeAnalytics.Summary.CurrentOrderCount, afterArchiveAnalytics.Summary.CurrentOrderCount);
        Assert.Equal(beforeAnalytics.Materials.Count, afterArchiveAnalytics.Materials.Count);

        // Повернення однієї відомості з архіву
        var unarchive = await harness.RepairOrders.UnarchiveOrderAsync(archived[0].Id);
        Assert.True(unarchive.IsSuccess);
        Assert.False(unarchive.Value.IsArchived);

        var closedAfterUnarchive = await harness.RepairOrders.GetOrdersAsync(
            new RepairOrderFilter(Status: RepairOrderStatus.Closed, IsArchived: false));
        Assert.Single(closedAfterUnarchive);
    }

    [Fact]
    public async Task ExportAndPurge_And_ResilientImport_SurvivesRenamedAndDeletedEntitiesWithoutDeductingStock()
    {
        using var harness = new TestHarness(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        await harness.InitializeAsync(seed: true);

        var materialsBefore = await harness.Stock.GetMaterialsAsync();
        var oilBefore = materialsBefore.Single(m => m.Name.Contains("Моторна олива"));
        var cableBefore = materialsBefore.Single(m => m.Name.Contains("Кабель ВВГнг"));

        var archiveJsonPath = Path.Combine(harness.TempDirectory, "archive_2026.json");
        var safetyBackupDir = Path.Combine(harness.TempDirectory, "safety_backups");

        var range = new ArchiveOrdersRangeRequest(
            ClosedFrom: null,
            ClosedTo: new DateTime(2026, 6, 30),
            IncludeAlreadyArchived: true);

        var purgeResult = await harness.RepairOrderArchive.ExportAndPurgeAsync(range, archiveJsonPath, safetyBackupDir);
        Assert.True(purgeResult.IsSuccess);
        Assert.Equal(3, purgeResult.Value.ExportedOrdersCount);
        Assert.True(File.Exists(archiveJsonPath));
        Assert.True(File.Exists(purgeResult.Value.SafetyBackupFilePath));
        Assert.StartsWith("pre_archive_", Path.GetFileName(purgeResult.Value.SafetyBackupFilePath));

        // Перевіряємо, що захисна копія позначається як IsSafetyBackup
        var listedBackups = await harness.Backup.ListBackupsAsync(safetyBackupDir);
        Assert.Single(listedBackups);
        Assert.True(listedBackups[0].IsSafetyBackup);

        // Залишки не змінилися після очищення
        var materialsAfterPurge = await harness.Stock.GetMaterialsAsync();
        Assert.Equal(oilBefore.Quantity, materialsAfterPurge.Single(m => m.Id == oilBefore.Id).Quantity);
        Assert.Equal(cableBefore.Quantity, materialsAfterPurge.Single(m => m.Id == cableBefore.Id).Quantity);

        // Імітуємо дрейф довідників і видалення даних:
        // видаляємо «Моторна олива», перейменовуємо категорію та техніку, змінюємо одиницю іншого матеріалу
        await harness.Stock.DeleteMaterialAsync(oilBefore.Id);

        await using (var db = await harness.DbContextFactory.CreateDbContextAsync())
        {
            var gen = await db.Equipment.FirstAsync(e => e.Name.Contains("Генератор"));
            gen.Name = "Генератор перейменований";

            var kovalenko = await db.Assignees.FirstAsync(a => a.Name.Contains("Коваленко"));
            kovalenko.Name = "Коваленко (новий запис)";

            // Змінюємо одиницю зберігання «Термоусадочна трубка» з м на шт. (несумісна родина!)
            var pcsUnit = await db.MeasurementUnits.FirstAsync(u => u.ShortName == "шт.");
            var heatShrink = await db.Materials.FirstAsync(m => m.Name.Contains("Термоусадочна трубка"));
            heatShrink.UnitId = pcsUnit.Id;

            await db.SaveChangesAsync();
        }

        // 1. Попередній перегляд архіву
        var preview = await harness.RepairOrderArchive.PreviewArchiveImportAsync(archiveJsonPath);
        Assert.True(preview.IsSuccess);
        Assert.Equal(3, preview.Value.TotalOrdersInFile);
        Assert.Equal(3, preview.Value.NewOrdersCount);
        Assert.Equal(0, preview.Value.DuplicateOrdersCount);
        Assert.True(preview.Value.MissingMaterialsCount >= 1);
        Assert.True(preview.Value.MissingEquipmentCount >= 1);
        Assert.True(preview.Value.MissingAssigneesCount >= 1);

        // 2. Імпорт архіву — має пройти без жодних помилок FK та несумісності одиниць
        var import1 = await harness.RepairOrderArchive.ImportArchiveAsync(archiveJsonPath);
        Assert.True(import1.IsSuccess);
        Assert.Equal(3, import1.Value.ImportedOrdersCount);
        Assert.Equal(0, import1.Value.SkippedDuplicatesCount);
        Assert.True(import1.Value.CreatedMaterialsCount >= 2); // видалена олива + архівна термоусадочна трубка

        // 3. Повторний імпорт того самого файлу пропускає всі 3 дублікати
        var import2 = await harness.RepairOrderArchive.ImportArchiveAsync(archiveJsonPath);
        Assert.True(import2.IsSuccess);
        Assert.Equal(0, import2.Value.ImportedOrdersCount);
        Assert.Equal(3, import2.Value.SkippedDuplicatesCount);

        // 4. Усі 3 завантажені відомості у стані Closed + IsArchived = true, залишок кабелю НЕ списаний повторно
        var archivedOrders = await harness.RepairOrders.GetOrdersAsync(
            new RepairOrderFilter(Status: RepairOrderStatus.Closed, IsArchived: true));
        Assert.Equal(3, archivedOrders.Count);

        var materialsAfterImport = await harness.Stock.GetMaterialsAsync();
        Assert.Equal(cableBefore.Quantity, materialsAfterImport.Single(m => m.Id == cableBefore.Id).Quantity);
        var restoredOil = materialsAfterImport.Single(m => m.Name == oilBefore.Name);
        Assert.Equal(0m, restoredOil.Quantity);

        // 5. Аналітика коректно працює по повторно завантажених архівних відомостях
        var analyticsResult = await harness.Analytics.GetConsumptionAnalyticsAsync(
            new DateTime(2026, 4, 1),
            new DateTime(2026, 6, 30));
        Assert.True(analyticsResult.IsSuccess);
        Assert.True(analyticsResult.Value.Summary.CurrentOrderCount > 0);
        Assert.True(analyticsResult.Value.Materials.Count > 0);
    }
}
