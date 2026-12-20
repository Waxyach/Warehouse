using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Data;
using Warehouse.Core.DependencyInjection;

namespace Warehouse.Tests;

internal sealed class FixedTimeProvider(DateTimeOffset fixedUtcNow) : TimeProvider
{
    private DateTimeOffset _current = fixedUtcNow;

    public override DateTimeOffset GetUtcNow() => _current;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan delta) => _current = _current.Add(delta);

    public void Set(DateTimeOffset utcNow) => _current = utcNow;
}

internal sealed class TestHarness : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public TestHarness(DateTimeOffset? fixedTime = null)
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "WarehouseTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        DatabasePath = Path.Combine(_tempDir, "warehouse_test.db");

        Time = new FixedTimeProvider(fixedTime ?? new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Time);
        services.AddWarehouseCore(opt => opt.DatabasePath = DatabasePath);

        _provider = services.BuildServiceProvider();
    }

    public string DatabasePath { get; }

    public string TempDirectory => _tempDir;

    public FixedTimeProvider Time { get; }

    public IDatabaseInitializer Initializer => _provider.GetRequiredService<IDatabaseInitializer>();

    public IDictionaryService Dictionaries => _provider.GetRequiredService<IDictionaryService>();

    public IStockService Stock => _provider.GetRequiredService<IStockService>();

    public IStockUndoRedoService UndoRedo => _provider.GetRequiredService<IStockUndoRedoService>();

    public IRepairOrderService RepairOrders => _provider.GetRequiredService<IRepairOrderService>();

    public IRepairOrderArchiveService RepairOrderArchive => _provider.GetRequiredService<IRepairOrderArchiveService>();

    public Microsoft.EntityFrameworkCore.IDbContextFactory<WarehouseDbContext> DbContextFactory =>
        _provider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<WarehouseDbContext>>();

    public IAnalyticsService Analytics => _provider.GetRequiredService<IAnalyticsService>();

    public IExportService Export => _provider.GetRequiredService<IExportService>();

    public IBackupService Backup => _provider.GetRequiredService<IBackupService>();

    public ISettingsService Settings => _provider.GetRequiredService<ISettingsService>();

    public IExcelImportService ExcelImport => _provider.GetRequiredService<IExcelImportService>();

    public async Task InitializeAsync(bool seed = true) =>
        await Initializer.InitializeAsync(seedSampleData: seed);

    public Task ConfigureIsolatedBackupsAsync() =>
        Settings.SaveAsync(Settings.Current with { BackupDirectory = Path.Combine(_tempDir, "Backups") });

    public void Dispose()
    {
        _provider.Dispose();
        SqliteConnection.ClearAllPools();

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ігноруємо помилки прибирання тимчасової теки у Windows
        }
    }
}

