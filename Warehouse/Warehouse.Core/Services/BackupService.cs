using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Services;

public sealed class BackupService(
    IDbContextFactory<WarehouseDbContext> dbContextFactory,
    IStockUndoRedoService undoRedoService,
    ISettingsService settingsService,
    TimeProvider timeProvider) : IBackupService
{
    private const string UnitsFile = "measurement_units.csv";
    private const string CategoriesFile = "categories.csv";
    private const string EquipmentFile = "equipment.csv";
    private const string AssigneesFile = "assignees.csv";
    private const string MaterialsFile = "materials.csv";
    private const string OrdersFile = "repair_orders.csv";
    private const string OrderItemsFile = "repair_order_items.csv";
    private const string TransactionsFile = "stock_transactions.csv";
    private const string ManifestFile = "manifest.json";
    private const int SupportedSchemaVersion = 1;

    private static readonly CsvConfiguration CsvConfig = new(CultureInfo.InvariantCulture)
    {
        HasHeaderRecord = true,
        MissingFieldFound = null
    };

    public async Task<Result<BackupSummaryDto>> CreateBackupAsync(
        string zipFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath))
        {
            return Result<BackupSummaryDto>.Fail(Error.Validation("Шлях до файлу резервної копії не вказано."));
        }

        var directory = Path.GetDirectoryName(zipFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var units = await db.MeasurementUnits.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new UnitCsvRow(x.Id, x.Name, x.ShortName, x.DecimalPlaces, x.BaseUnitId, x.FactorToBase))
            .ToListAsync(cancellationToken);

        var categories = await db.Categories.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new CategoryCsvRow(x.Id, x.Name, x.ColorHex, x.SortOrder))
            .ToListAsync(cancellationToken);

        var equipment = await db.Equipment.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new EquipmentCsvRow(x.Id, x.Name, x.Notes))
            .ToListAsync(cancellationToken);

        var assignees = await db.Assignees.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new AssigneeCsvRow(x.Id, x.Name, x.Notes))
            .ToListAsync(cancellationToken);

        var materials = await db.Materials.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new MaterialCsvRow(x.Id, x.Name, x.Quantity, x.CategoryId, x.UnitId))
            .ToListAsync(cancellationToken);

        var orders = await db.RepairOrders.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new RepairOrderCsvRow
            {
                Id = x.Id,
                OrderNumber = x.OrderNumber,
                Status = (int)x.Status,
                AssigneeId = x.AssigneeId,
                EquipmentId = x.EquipmentId,
                Description = x.Description,
                CreatedAt = x.CreatedAt,
                ClosedAt = x.ClosedAt,
                IsArchived = x.IsArchived
            })
            .ToListAsync(cancellationToken);

        var orderItems = await db.RepairOrderItems.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new RepairOrderItemCsvRow(x.Id, x.RepairOrderId, x.MaterialId, x.UnitId, x.Quantity))
            .ToListAsync(cancellationToken);

        var transactions = await db.StockTransactions.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new StockTransactionCsvRow(x.Id, x.MaterialId, x.DeltaQuantity, x.BalanceAfter, x.UnitShortName, (int)x.OperationType, x.RepairOrderId, x.Comment, x.CreatedAt))
            .ToListAsync(cancellationToken);

        var createdAt = timeProvider.GetLocalNow().DateTime;

        await using (var fs = new FileStream(zipFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
        {
            WriteCsvEntry(archive, UnitsFile, units);
            WriteCsvEntry(archive, CategoriesFile, categories);
            WriteCsvEntry(archive, EquipmentFile, equipment);
            WriteCsvEntry(archive, AssigneesFile, assignees);
            WriteCsvEntry(archive, MaterialsFile, materials);
            WriteCsvEntry(archive, OrdersFile, orders);
            WriteCsvEntry(archive, OrderItemsFile, orderItems);
            WriteCsvEntry(archive, TransactionsFile, transactions);

            var manifest = new BackupManifest(
                SchemaVersion: SupportedSchemaVersion,
                CreatedAt: createdAt,
                MeasurementUnitsCount: units.Count,
                CategoriesCount: categories.Count,
                EquipmentCount: equipment.Count,
                AssigneesCount: assignees.Count,
                MaterialsCount: materials.Count,
                RepairOrdersCount: orders.Count,
                RepairOrderItemsCount: orderItems.Count,
                StockTransactionsCount: transactions.Count);

            var manifestEntry = archive.CreateEntry(ManifestFile, CompressionLevel.Optimal);
            await using var manifestStream = manifestEntry.Open();
            await JsonSerializer.SerializeAsync(manifestStream, manifest, new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
        }

        return Result<BackupSummaryDto>.Ok(new BackupSummaryDto(
            zipFilePath,
            createdAt,
            units.Count,
            categories.Count,
            equipment.Count,
            assignees.Count,
            materials.Count,
            orders.Count,
            orderItems.Count,
            transactions.Count));
    }

    public async Task<Result<BackupSummaryDto>> RestoreBackupAsync(
        string zipFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            return Result<BackupSummaryDto>.Fail(Error.NotFound("Файл резервної копії не знайдено."));
        }

        List<UnitCsvRow> units;
        List<CategoryCsvRow> categories;
        List<EquipmentCsvRow> equipment;
        List<AssigneeCsvRow> assignees;
        List<MaterialCsvRow> materials;
        List<RepairOrderCsvRow> orders;
        List<RepairOrderItemCsvRow> orderItems;
        List<StockTransactionCsvRow> transactions;

        try
        {
            using var archive = ZipFile.OpenRead(zipFilePath);

            var manifestEntry = archive.GetEntry(ManifestFile)
                ?? throw new InvalidDataException($"У архіві відсутній обов'язковий файл «{ManifestFile}».");

            BackupManifest? manifest;
            await using (var manifestStream = manifestEntry.Open())
            {
                manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(manifestStream, cancellationToken: cancellationToken);
            }

            if (manifest is null)
            {
                throw new InvalidDataException("Файл «manifest.json» порожній або має некоректну структуру.");
            }

            if (manifest.SchemaVersion != SupportedSchemaVersion)
            {
                throw new InvalidDataException($"Непідтримувана версія схеми резервної копії: {manifest.SchemaVersion}.");
            }

            units = ReadCsvEntry<UnitCsvRow>(archive, UnitsFile);
            categories = ReadCsvEntry<CategoryCsvRow>(archive, CategoriesFile);
            equipment = ReadCsvEntry<EquipmentCsvRow>(archive, EquipmentFile);
            assignees = ReadCsvEntry<AssigneeCsvRow>(archive, AssigneesFile);
            materials = ReadCsvEntry<MaterialCsvRow>(archive, MaterialsFile);
            orders = ReadCsvEntry<RepairOrderCsvRow>(archive, OrdersFile);
            orderItems = ReadCsvEntry<RepairOrderItemCsvRow>(archive, OrderItemsFile);
            transactions = ReadCsvEntry<StockTransactionCsvRow>(archive, TransactionsFile);
        }
        catch (Exception ex)
        {
            return Result<BackupSummaryDto>.Fail(Error.BackupInvalid(
                $"Пошкоджений або несумісний архів резервної копії: {ex.Message}"));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        // У SQLite PRAGMA foreign_keys працює лише поза транзакцією.
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;", cancellationToken);

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            await db.Database.ExecuteSqlRawAsync("DELETE FROM StockTransactions;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM RepairOrderItems;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM RepairOrders;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Materials;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Assignees;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Equipment;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Categories;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM MeasurementUnits;", cancellationToken);

            // Базові одиниці додаємо раніше за похідні, щоб зберегти коректні посилання.
            var orderedUnits = TopologicalSortUnits(units);
            db.MeasurementUnits.AddRange(orderedUnits.Select(u => new MeasurementUnit
            {
                Id = u.Id,
                Name = u.Name,
                ShortName = u.ShortName,
                DecimalPlaces = u.DecimalPlaces,
                BaseUnitId = u.BaseUnitId,
                FactorToBase = u.FactorToBase
            }));

            db.Categories.AddRange(categories.Select(c => new Category
            {
                Id = c.Id,
                Name = c.Name,
                ColorHex = c.ColorHex,
                SortOrder = c.SortOrder
            }));

            db.Equipment.AddRange(equipment.Select(e => new Equipment
            {
                Id = e.Id,
                Name = e.Name,
                Notes = string.IsNullOrEmpty(e.Notes) ? null : e.Notes
            }));

            db.Assignees.AddRange(assignees.Select(a => new Assignee
            {
                Id = a.Id,
                Name = a.Name,
                Notes = string.IsNullOrEmpty(a.Notes) ? null : a.Notes
            }));

            db.Materials.AddRange(materials.Select(m => new Material
            {
                Id = m.Id,
                Name = m.Name,
                Quantity = m.Quantity,
                CategoryId = m.CategoryId,
                UnitId = m.UnitId
            }));

            db.RepairOrders.AddRange(orders.Select(o => new RepairOrder
            {
                Id = o.Id,
                OrderNumber = o.OrderNumber,
                Status = (RepairOrderStatus)o.Status,
                AssigneeId = o.AssigneeId,
                EquipmentId = o.EquipmentId,
                Description = string.IsNullOrEmpty(o.Description) ? null : o.Description,
                CreatedAt = o.CreatedAt,
                ClosedAt = o.ClosedAt,
                IsArchived = o.IsArchived
            }));

            db.RepairOrderItems.AddRange(orderItems.Select(i => new RepairOrderItem
            {
                Id = i.Id,
                RepairOrderId = i.RepairOrderId,
                MaterialId = i.MaterialId,
                UnitId = i.UnitId,
                Quantity = i.Quantity
            }));

            db.StockTransactions.AddRange(transactions.Select(t => new StockTransaction
            {
                Id = t.Id,
                MaterialId = t.MaterialId,
                DeltaQuantity = t.DeltaQuantity,
                BalanceAfter = t.BalanceAfter,
                UnitShortName = t.UnitShortName,
                OperationType = (StockOperationType)t.OperationType,
                RepairOrderId = t.RepairOrderId,
                Comment = string.IsNullOrEmpty(t.Comment) ? null : t.Comment,
                CreatedAt = t.CreatedAt
            }));

            await db.SaveChangesAsync(cancellationToken);

            // Оскільки foreign_keys тимчасово вимкнено, перевіряємо посилальну цілісність вручну перед комітом.
            await using var fkCmd = connection.CreateCommand();
            fkCmd.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await fkCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return Result<BackupSummaryDto>.Fail(Error.BackupInvalid(
                    "Відновлення скасовано: у резервній копії порушено цілісність зовнішніх ключів."));
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            return Result<BackupSummaryDto>.Fail(Error.BackupInvalid(
                $"Помилка відновлення бази даних із резервної копії: {ex.Message}"));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", cancellationToken);
        }

        undoRedoService.Clear();

        return Result<BackupSummaryDto>.Ok(new BackupSummaryDto(
            zipFilePath,
            timeProvider.GetLocalNow().DateTime,
            units.Count,
            categories.Count,
            equipment.Count,
            assignees.Count,
            materials.Count,
            orders.Count,
            orderItems.Count,
            transactions.Count));
    }

    public Task<IReadOnlyList<LocalBackupFileDto>> ListBackupsAsync(
        string directoryPath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<LocalBackupFileDto>>(() =>
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            {
                return [];
            }

            var results = new List<LocalBackupFileDto>();
            foreach (var filePath in Directory.EnumerateFiles(directoryPath, "*.zip", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var info = new FileInfo(filePath);
                    var createdAt = info.LastWriteTime;
                    int? materialsCount = null;
                    int? ordersCount = null;

                    try
                    {
                        using var archive = ZipFile.OpenRead(filePath);
                        var manifestEntry = archive.GetEntry(ManifestFile);
                        if (manifestEntry is not null)
                        {
                            using var stream = manifestEntry.Open();
                            var manifest = JsonSerializer.Deserialize<BackupManifest>(stream);
                            if (manifest is not null)
                            {
                                createdAt = manifest.CreatedAt;
                                materialsCount = manifest.MaterialsCount;
                                ordersCount = manifest.RepairOrdersCount;
                            }
                        }
                    }
                    catch
                    {
                        // Якщо manifest.json відсутній або пошкоджений, беремо дату з метаданих файлу.
                    }

                    var isSafety = info.Name.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase)
                        || info.Name.StartsWith("pre_import_", StringComparison.OrdinalIgnoreCase)
                        || info.Name.StartsWith("pre_archive_", StringComparison.OrdinalIgnoreCase);
                    results.Add(new LocalBackupFileDto(
                        info.FullName,
                        info.Name,
                        createdAt,
                        info.Length,
                        isSafety,
                        materialsCount,
                        ordersCount));
                }
                catch
                {
                    // Пропускаємо файли, до яких тимчасово немає доступу
                }
            }

            return results
                .OrderByDescending(b => b.CreatedAt)
                .ThenByDescending(b => b.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    public async Task<Result<BackupSummaryDto>> CreateManagedBackupAsync(
        string directoryPath,
        string filePrefix = "Warehouse_Backup",
        int? maxBackupsToKeep = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return Result<BackupSummaryDto>.Fail(Error.Validation("Папку для резервних копій не вказано."));
        }

        try
        {
            Directory.CreateDirectory(directoryPath);
        }
        catch (Exception ex)
        {
            return Result<BackupSummaryDto>.Fail(Error.Unexpected($"Не вдалося створити папку резервних копій: {ex.Message}"));
        }

        var now = timeProvider.GetLocalNow().DateTime;
        var safePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "Warehouse_Backup" : filePrefix.Trim();
        var baseName = $"{safePrefix}_{now:yyyy-MM-dd_HH-mm-ss}";
        var targetPath = Path.Combine(directoryPath, $"{baseName}.zip");

        var counter = 1;
        while (File.Exists(targetPath))
        {
            targetPath = Path.Combine(directoryPath, $"{baseName}_{counter}.zip");
            counter++;
        }

        var createResult = await CreateBackupAsync(targetPath, cancellationToken);
        if (createResult.IsFailure)
        {
            return createResult;
        }

        if (maxBackupsToKeep is int limit and > 0)
        {
            await PruneOldBackupsAsync(directoryPath, limit, cancellationToken);
        }

        return createResult;
    }

    public async Task<Result<BackupSummaryDto>> RestoreWithSafetyBackupAsync(
        string zipFilePath,
        string safetyBackupDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            return Result<BackupSummaryDto>.Fail(Error.NotFound("Файл резервної копії не знайдено."));
        }

        var safetyDir = string.IsNullOrWhiteSpace(safetyBackupDirectory)
            ? settingsService.Current.BackupDirectory
            : safetyBackupDirectory;

        var safetyResult = await CreateManagedBackupAsync(
            safetyDir,
            filePrefix: "pre_restore",
            maxBackupsToKeep: null,
            cancellationToken);

        if (safetyResult.IsFailure)
        {
            return Result<BackupSummaryDto>.Fail(Error.Unexpected(
                $"Відновлення скасовано: не вдалося створити захисну копію поточної бази ({safetyResult.Error!.Message})."));
        }

        return await RestoreBackupAsync(zipFilePath, cancellationToken);
    }

    public Task<Result> DeleteBackupFileAsync(string zipFilePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            return Task.FromResult(Result.Fail(Error.NotFound("Файл резервної копії не знайдено.")));
        }

        try
        {
            File.Delete(zipFilePath);
            return Task.FromResult(Result.Ok());
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Fail(Error.Unexpected($"Не вдалося видалити файл резервної копії: {ex.Message}")));
        }
    }

    public async Task<Result<BackupSummaryDto?>> RunAutoBackupIfDueAsync(
        AutoBackupMode trigger,
        CancellationToken cancellationToken = default)
    {
        if (trigger == AutoBackupMode.Disabled)
        {
            return Result<BackupSummaryDto?>.Ok(null);
        }

        var cfg = settingsService.Current;
        if (cfg.AutoBackupMode != trigger || string.IsNullOrWhiteSpace(cfg.BackupDirectory))
        {
            return Result<BackupSummaryDto?>.Ok(null);
        }

        var now = timeProvider.GetLocalNow().DateTime;
        if (trigger == AutoBackupMode.OnStartup && cfg.LastAutoBackupAt.HasValue)
        {
            var elapsedDays = (now - cfg.LastAutoBackupAt.Value).TotalDays;
            if (elapsedDays < Math.Max(1, cfg.AutoBackupIntervalDays))
            {
                return Result<BackupSummaryDto?>.Ok(null);
            }
        }

        var backupResult = await CreateManagedBackupAsync(
            cfg.BackupDirectory,
            filePrefix: "Warehouse_AutoBackup",
            maxBackupsToKeep: cfg.MaxBackupCount,
            cancellationToken);

        if (backupResult.IsFailure)
        {
            return Result<BackupSummaryDto?>.Fail(backupResult.Error!);
        }

        var updatedSettings = cfg with { LastAutoBackupAt = backupResult.Value.Timestamp };
        await settingsService.SaveAsync(updatedSettings, cancellationToken);

        return Result<BackupSummaryDto?>.Ok(backupResult.Value);
    }

    private async Task PruneOldBackupsAsync(string directoryPath, int maxRegularBackups, CancellationToken cancellationToken)
    {
        var all = await ListBackupsAsync(directoryPath, cancellationToken);
        var regular = all.Where(b => !b.IsSafetyBackup).ToList();
        if (regular.Count <= maxRegularBackups)
        {
            return;
        }

        foreach (var stale in regular.Skip(maxRegularBackups))
        {
            try
            {
                if (File.Exists(stale.FilePath))
                {
                    File.Delete(stale.FilePath);
                }
            }
            catch
            {
                // Не перериваємо операцію, якщо окремий старий файл заблоковано
            }
        }
    }

    private static void WriteCsvEntry<T>(ZipArchive archive, string entryName, IEnumerable<T> rows)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        using var csv = new CsvWriter(writer, CsvConfig);
        csv.WriteRecords(rows);
    }

    private static List<T> ReadCsvEntry<T>(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new InvalidDataException($"У архіві відсутній обов'язковий файл «{entryName}».");

        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var csv = new CsvReader(reader, CsvConfig);
        return csv.GetRecords<T>().ToList();
    }

    private static List<UnitCsvRow> TopologicalSortUnits(List<UnitCsvRow> units)
    {
        var result = new List<UnitCsvRow>(units.Count);
        var added = new HashSet<int>();
        var remaining = new List<UnitCsvRow>(units);

        while (remaining.Count > 0)
        {
            var progressed = false;
            for (var i = remaining.Count - 1; i >= 0; i--)
            {
                var u = remaining[i];
                if (u.BaseUnitId is null || added.Contains(u.BaseUnitId.Value))
                {
                    result.Add(u);
                    added.Add(u.Id);
                    remaining.RemoveAt(i);
                    progressed = true;
                }
            }

            if (!progressed)
            {
                result.AddRange(remaining);
                break;
            }
        }

        return result;
    }

    private sealed record BackupManifest(
        int SchemaVersion,
        DateTime CreatedAt,
        int MeasurementUnitsCount,
        int CategoriesCount,
        int EquipmentCount,
        int AssigneesCount,
        int MaterialsCount,
        int RepairOrdersCount,
        int RepairOrderItemsCount,
        int StockTransactionsCount);

    private sealed record UnitCsvRow(int Id, string Name, string ShortName, int DecimalPlaces, int? BaseUnitId, decimal FactorToBase);
    private sealed record CategoryCsvRow(int Id, string Name, string ColorHex, int SortOrder);
    private sealed record EquipmentCsvRow(int Id, string Name, string? Notes);
    private sealed record AssigneeCsvRow(int Id, string Name, string? Notes);
    private sealed record MaterialCsvRow(int Id, string Name, decimal Quantity, int CategoryId, int UnitId);
    private sealed class RepairOrderCsvRow
    {
        public int Id { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        public int Status { get; set; }
        public int? AssigneeId { get; set; }
        public int? EquipmentId { get; set; }
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }

        [CsvHelper.Configuration.Attributes.Optional]
        [CsvHelper.Configuration.Attributes.Default(false)]
        public bool IsArchived { get; set; }
    }
    private sealed record RepairOrderItemCsvRow(int Id, int RepairOrderId, int MaterialId, int UnitId, decimal Quantity);
    private sealed record StockTransactionCsvRow(int Id, int MaterialId, decimal DeltaQuantity, decimal BalanceAfter, string UnitShortName, int OperationType, int? RepairOrderId, string? Comment, DateTime CreatedAt);
}

