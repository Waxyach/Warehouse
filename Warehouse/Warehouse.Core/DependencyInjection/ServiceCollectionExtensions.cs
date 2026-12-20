using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Data;
using Warehouse.Core.Services;

namespace Warehouse.Core.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddWarehouseCore(
        this IServiceCollection services,
        Action<WarehouseDatabaseOptions>? configure = null)
    {
        var options = new WarehouseDatabaseOptions();
        configure?.Invoke(options);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddSingleton<SqlitePragmaInterceptor>();

        services.AddDbContextFactory<WarehouseDbContext>((sp, dbOptions) =>
        {
            var dbCfg = sp.GetRequiredService<WarehouseDatabaseOptions>();
            var pragmaInterceptor = sp.GetRequiredService<SqlitePragmaInterceptor>();

            dbOptions.UseSqlite(dbCfg.ResolveConnectionString())
                     .AddInterceptors(pragmaInterceptor);
        });

        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddSingleton<StockUndoRedoService>();
        services.AddSingleton<IStockUndoRedoService>(sp => sp.GetRequiredService<StockUndoRedoService>());

        services.AddSingleton<IDictionaryService, DictionaryService>();
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<IRepairOrderService, RepairOrderService>();
        services.AddSingleton<IRepairOrderArchiveService, RepairOrderArchiveService>();
        services.AddSingleton<IAnalyticsService, AnalyticsService>();
        services.AddSingleton<IExportService, ExportService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IExcelImportService, ExcelImportService>();

        return services;
    }
}

