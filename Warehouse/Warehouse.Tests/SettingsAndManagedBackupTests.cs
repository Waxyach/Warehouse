using Warehouse.Core.Contracts.Settings;
using Xunit;

namespace Warehouse.Tests;

public sealed class SettingsAndManagedBackupTests
{
    [Fact]
    public async Task SettingsService_PersistsClampsAndResetsDefaults()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: false);

        var defaults = harness.Settings.Current;
        Assert.Equal("РВ", defaults.RepairOrderNumberPrefix);
        Assert.Equal(50, defaults.UndoStackDepth);
        Assert.Equal(10, defaults.MaxBackupCount);

        var customBackupDir = Path.Combine(harness.TempDirectory, "CustomBackups");
        await harness.Settings.SaveAsync(defaults with
        {
            BackupDirectory = customBackupDir,
            AutoBackupMode = AutoBackupMode.OnExit,
            AutoBackupIntervalDays = 500, // обмежується до 90
            MaxBackupCount = 0,           // обмежується до 1
            RepairOrderNumberPrefix = "  АКТ  ",
            UndoStackDepth = 999,         // обмежується до 200
            CollapseCategoriesOnStartup = true,
            AutoOpenExportedFiles = true,
            DefaultStatisticsPeriod = DefaultAnalyticsPeriod.Quarter,
            DefaultStatisticsCompareWithPrevious = false
        });

        var reloaded = await harness.Settings.LoadAsync();
        Assert.Equal(customBackupDir, reloaded.BackupDirectory);
        Assert.Equal(AutoBackupMode.OnExit, reloaded.AutoBackupMode);
        Assert.Equal(90, reloaded.AutoBackupIntervalDays);
        Assert.Equal(1, reloaded.MaxBackupCount);
        Assert.Equal("АКТ", reloaded.RepairOrderNumberPrefix);
        Assert.Equal(200, reloaded.UndoStackDepth);
        Assert.True(reloaded.CollapseCategoriesOnStartup);
        Assert.True(reloaded.AutoOpenExportedFiles);
        Assert.Equal(DefaultAnalyticsPeriod.Quarter, reloaded.DefaultStatisticsPeriod);
        Assert.False(reloaded.DefaultStatisticsCompareWithPrevious);

        var reset = await harness.Settings.ResetToDefaultsAsync();
        Assert.Equal("РВ", reset.RepairOrderNumberPrefix);
        Assert.Equal(50, reset.UndoStackDepth);
        Assert.Equal(AutoBackupMode.OnStartup, reset.AutoBackupMode);
    }

    [Fact]
    public async Task RepairOrderService_UsesCustomPrefixFromSettings()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        await harness.Settings.SaveAsync(harness.Settings.Current with
        {
            RepairOrderNumberPrefix = "ЗН"
        });

        var next = await harness.RepairOrders.GenerateNextOrderNumberAsync();
        Assert.Equal("ЗН-2026-0001", next);
    }

    [Fact]
    public async Task UndoRedoService_RespectsConfiguredUndoStackDepth()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        await harness.Settings.SaveAsync(harness.Settings.Current with { UndoStackDepth = 5 });

        var material = (await harness.Stock.GetMaterialsAsync()).First();
        for (var i = 1; i <= 8; i++)
        {
            var res = await harness.Stock.AdjustQuantityAsync(material.Id, material.Quantity + i);
            Assert.True(res.IsSuccess);
        }

        Assert.Equal(5, harness.UndoRedo.UndoCount);
    }

    [Fact]
    public async Task ManagedBackup_RetentionSafetyRestoreAndAutoBackupWorkEndToEnd()
    {
        using var harness = new TestHarness();
        await harness.InitializeAsync(seed: true);

        var backupDir = Path.Combine(harness.TempDirectory, "Backups");
        await harness.Settings.SaveAsync(harness.Settings.Current with
        {
            BackupDirectory = backupDir,
            AutoBackupMode = AutoBackupMode.OnStartup,
            AutoBackupIntervalDays = 2,
            MaxBackupCount = 2
        });

        // 1. Перший автобекап при запуску має створитися
        var auto1 = await harness.Backup.RunAutoBackupIfDueAsync(AutoBackupMode.OnStartup);
        Assert.True(auto1.IsSuccess);
        Assert.NotNull(auto1.Value);

        // 2. Повторний запуск через 1 день (< 2 дні) — пропускається
        harness.Time.Advance(TimeSpan.FromDays(1));
        var autoSkipped = await harness.Backup.RunAutoBackupIfDueAsync(AutoBackupMode.OnStartup);
        Assert.True(autoSkipped.IsSuccess);
        Assert.Null(autoSkipped.Value);

        // 3. Створюємо ще 2 копії з лімітом MaxBackupCount = 2 -> має лишитись лише 2 регулярні копії
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var manual1 = await harness.Backup.CreateManagedBackupAsync(backupDir, "Warehouse_Backup", maxBackupsToKeep: 2);
        Assert.True(manual1.IsSuccess);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var manual2 = await harness.Backup.CreateManagedBackupAsync(backupDir, "Warehouse_Backup", maxBackupsToKeep: 2);
        Assert.True(manual2.IsSuccess);

        var listed = await harness.Backup.ListBackupsAsync(backupDir);
        Assert.Equal(2, listed.Count(b => !b.IsSafetyBackup));

        // 4. Змінюємо залишок і відновлюємо з захисною копією
        var material = (await harness.Stock.GetMaterialsAsync()).First();
        var originalQty = material.Quantity;
        await harness.Stock.AdjustQuantityAsync(material.Id, originalQty + 99m);

        var restoreResult = await harness.Backup.RestoreWithSafetyBackupAsync(manual2.Value.FilePath, backupDir);
        Assert.True(restoreResult.IsSuccess);

        var afterRestore = await harness.Stock.GetMaterialByIdAsync(material.Id);
        Assert.Equal(originalQty, afterRestore!.Quantity);

        var listedAfterRestore = await harness.Backup.ListBackupsAsync(backupDir);
        Assert.Contains(listedAfterRestore, b => b.IsSafetyBackup && b.FileName.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase));
    }
}

