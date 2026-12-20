using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;
using Warehouse.Core.Domain.Services;

namespace Warehouse.Core.Services;

public sealed partial class RepairOrderArchiveService(
    IDbContextFactory<WarehouseDbContext> dbContextFactory,
    IBackupService backupService,
    ISettingsService settingsService,
    TimeProvider timeProvider) : IRepairOrderArchiveService
{
    private const int CurrentSchemaVersion = 1;
    private const string DefaultArchiveCategoryName = "Архівні матеріали";
    private const string DefaultArchiveCategoryColor = "#64748B";
    private const string FallbackAssigneeName = "Архівний відповідальний";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<int> CountArchivableOrdersAsync(
        ArchiveOrdersRangeRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await BuildClosedRangeQuery(db, request).CountAsync(cancellationToken);
    }

    public async Task<Result<ArchiveMoveResultDto>> MoveToArchiveAsync(
        ArchiveOrdersRangeRequest request,
        CancellationToken cancellationToken = default)
    {
        var normalizedRequest = request with { IncludeAlreadyArchived = false };
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var orders = await BuildClosedRangeQuery(db, normalizedRequest).ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return Result<ArchiveMoveResultDto>.Fail(Error.Validation(
                "За вибраний період не знайдено закритих відомостей для перенесення в архів."));
        }

        foreach (var order in orders)
        {
            order.IsArchived = true;
        }

        await db.SaveChangesAsync(cancellationToken);
        return Result<ArchiveMoveResultDto>.Ok(new ArchiveMoveResultDto(orders.Count));
    }

    public async Task<Result<ArchivePurgeResultDto>> ExportAndPurgeAsync(
        ArchiveOrdersRangeRequest request,
        string archiveFilePath,
        string? safetyBackupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(archiveFilePath))
        {
            return Result<ArchivePurgeResultDto>.Fail(Error.Validation("Шлях до файлу архіву не вказано."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var orders = await BuildClosedRangeQuery(db, request)
            .Include(o => o.Assignee)
            .Include(o => o.Equipment)
            .Include(o => o.Items)
                .ThenInclude(i => i.Unit)
                    .ThenInclude(u => u.BaseUnit)
            .Include(o => o.Items)
                .ThenInclude(i => i.Material)
                    .ThenInclude(m => m.Category)
            .Include(o => o.Items)
                .ThenInclude(i => i.Material)
                    .ThenInclude(m => m.Unit)
                        .ThenInclude(u => u.BaseUnit)
            .OrderBy(o => o.ClosedAt)
            .ThenBy(o => o.Id)
            .ToListAsync(cancellationToken);

        if (orders.Count == 0)
        {
            return Result<ArchivePurgeResultDto>.Fail(Error.Validation(
                "За вибраний період не знайдено закритих відомостей для вивантаження."));
        }

        var backupDir = string.IsNullOrWhiteSpace(safetyBackupDirectory)
            ? settingsService.Current.BackupDirectory
            : safetyBackupDirectory;

        var safetyResult = await backupService.CreateManagedBackupAsync(
            backupDir,
            filePrefix: "pre_archive",
            maxBackupsToKeep: null,
            cancellationToken);

        if (safetyResult.IsFailure)
        {
            return Result<ArchivePurgeResultDto>.Fail(Error.Unexpected(
                $"Очищення скасовано: не вдалося створити захисну резервну копію ({safetyResult.Error!.Message})."));
        }

        var exportedItemsCount = 0;
        var archiveRecords = new List<ArchivedRepairOrderRecord>(orders.Count);
        foreach (var order in orders)
        {
            var items = order.Items
                .OrderBy(i => i.Id)
                .Select(i => new ArchivedRepairOrderItemRecord(
                    MaterialName: i.Material.Name,
                    CategoryName: i.Material.Category.Name,
                    CategoryColorHex: i.Material.Category.ColorHex,
                    Quantity: i.Quantity,
                    ItemUnit: CreateUnitSnapshot(i.Unit),
                    MaterialUnit: CreateUnitSnapshot(i.Material.Unit)))
                .ToList();

            exportedItemsCount += items.Count;

            archiveRecords.Add(new ArchivedRepairOrderRecord(
                OrderNumber: order.OrderNumber,
                CreatedAt: order.CreatedAt,
                ClosedAt: order.ClosedAt ?? order.CreatedAt,
                Description: order.Description,
                AssigneeName: order.Assignee?.Name,
                AssigneeNotes: order.Assignee?.Notes,
                EquipmentName: order.Equipment?.Name,
                EquipmentNotes: order.Equipment?.Notes,
                Items: items));
        }

        var archivePayload = new RepairOrderArchiveFile(
            SchemaVersion: CurrentSchemaVersion,
            ExportedAt: timeProvider.GetLocalNow().DateTime,
            Orders: archiveRecords);

        try
        {
            var directory = Path.GetDirectoryName(archiveFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var fs = new FileStream(archiveFilePath, FileMode.Create, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(fs, archivePayload, JsonOptions, cancellationToken);
            await fs.FlushAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            return Result<ArchivePurgeResultDto>.Fail(Error.Unexpected(
                $"Не вдалося записати файл архіву: {ex.Message}"));
        }

        if (!File.Exists(archiveFilePath) || new FileInfo(archiveFilePath).Length == 0)
        {
            return Result<ArchivePurgeResultDto>.Fail(Error.Unexpected(
                "Очищення скасовано: файл архіву порожній або не створений."));
        }

        // Видаляємо вивантажені відомості без перерахунку поточних залишків складу.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.RepairOrders.RemoveRange(orders);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Result<ArchivePurgeResultDto>.Ok(new ArchivePurgeResultDto(
            archiveFilePath,
            safetyResult.Value.FilePath,
            orders.Count,
            exportedItemsCount));
    }

    public async Task<Result<ArchiveImportPreviewDto>> PreviewArchiveImportAsync(
        string archiveFilePath,
        CancellationToken cancellationToken = default)
    {
        var parseResult = await ReadArchiveFileAsync(archiveFilePath, cancellationToken);
        if (parseResult.IsFailure)
        {
            return Result<ArchiveImportPreviewDto>.Fail(parseResult.Error!);
        }

        var file = parseResult.Value;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var existingOrderNumbers = (await db.RepairOrders.AsNoTracking().Select(o => o.OrderNumber).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingAssignees = (await db.Assignees.AsNoTracking().Select(a => a.Name).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingEquipment = (await db.Equipment.AsNoTracking().Select(e => e.Name).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingCategories = (await db.Categories.AsNoTracking().Select(c => c.Name).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingUnits = await db.MeasurementUnits.AsNoTracking().ToListAsync(cancellationToken);
        var existingUnitShortNames = existingUnits.Select(u => u.ShortName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingUnitNames = existingUnits.Select(u => u.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingMaterials = (await db.Materials.AsNoTracking().Select(m => m.Name).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var seenOrderNumbers = new HashSet<string>(existingOrderNumbers, StringComparer.OrdinalIgnoreCase);
        var missingAssignees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingEquipment = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingUnits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var newOrders = 0;
        var duplicates = 0;
        var totalItemsInNewOrders = 0;

        foreach (var order in file.Orders)
        {
            var number = order.OrderNumber?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(number) || !seenOrderNumbers.Add(number))
            {
                duplicates++;
                continue;
            }

            newOrders++;

            var assigneeName = order.AssigneeName?.Trim();
            var equipmentName = order.EquipmentName?.Trim();

            if (!string.IsNullOrWhiteSpace(assigneeName) && !existingAssignees.Contains(assigneeName))
            {
                missingAssignees.Add(assigneeName);
            }

            if (!string.IsNullOrWhiteSpace(equipmentName) && !existingEquipment.Contains(equipmentName))
            {
                missingEquipment.Add(equipmentName);
            }

            if (string.IsNullOrWhiteSpace(assigneeName) && string.IsNullOrWhiteSpace(equipmentName)
                && !existingAssignees.Contains(FallbackAssigneeName))
            {
                missingAssignees.Add(FallbackAssigneeName);
            }

            foreach (var item in order.Items ?? [])
            {
                if (item.Quantity <= 0m || string.IsNullOrWhiteSpace(item.MaterialName))
                {
                    continue;
                }

                totalItemsInNewOrders++;

                var categoryName = string.IsNullOrWhiteSpace(item.CategoryName)
                    ? DefaultArchiveCategoryName
                    : item.CategoryName.Trim();
                if (!existingCategories.Contains(categoryName))
                {
                    missingCategories.Add(categoryName);
                }

                TrackMissingUnit(item.ItemUnit, existingUnitShortNames, existingUnitNames, missingUnits);
                if (item.MaterialUnit is not null)
                {
                    TrackMissingUnit(item.MaterialUnit, existingUnitShortNames, existingUnitNames, missingUnits);
                }

                var materialName = item.MaterialName.Trim();
                if (!existingMaterials.Contains(materialName))
                {
                    missingMaterials.Add(materialName);
                }
            }
        }

        return Result<ArchiveImportPreviewDto>.Ok(new ArchiveImportPreviewDto(
            archiveFilePath,
            file.SchemaVersion,
            file.ExportedAt,
            file.Orders.Count,
            newOrders,
            duplicates,
            totalItemsInNewOrders,
            missingMaterials.Count,
            missingCategories.Count,
            missingUnits.Count,
            missingEquipment.Count,
            missingAssignees.Count));
    }

    public async Task<Result<ArchiveImportResultDto>> ImportArchiveAsync(
        string archiveFilePath,
        CancellationToken cancellationToken = default)
    {
        var parseResult = await ReadArchiveFileAsync(archiveFilePath, cancellationToken);
        if (parseResult.IsFailure)
        {
            return Result<ArchiveImportResultDto>.Fail(parseResult.Error!);
        }

        var file = parseResult.Value;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var existingOrderNumbers = (await db.RepairOrders.AsNoTracking().Select(o => o.OrderNumber).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var assigneesByName = (await db.Assignees.ToListAsync(cancellationToken))
            .ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var equipmentByName = (await db.Equipment.ToListAsync(cancellationToken))
            .ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var categories = await db.Categories.ToListAsync(cancellationToken);
        var categoriesByName = categories.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var maxCategorySortOrder = categories.Count > 0 ? categories.Max(c => c.SortOrder) : -1;

        var units = await db.MeasurementUnits.ToListAsync(cancellationToken);
        var unitById = units.ToDictionary(u => u.Id);
        var unitByShortName = units.ToDictionary(u => u.ShortName, StringComparer.OrdinalIgnoreCase);
        var unitByName = units.ToDictionary(u => u.Name, StringComparer.OrdinalIgnoreCase);

        var materialsByName = (await db.Materials.ToListAsync(cancellationToken))
            .ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);

        var importedOrders = 0;
        var skippedDuplicates = 0;
        var createdMaterials = 0;
        var createdCategories = 0;
        var createdUnits = 0;
        var createdEquipment = 0;
        var createdAssignees = 0;

        foreach (var archivedOrder in file.Orders)
        {
            var orderNumber = archivedOrder.OrderNumber?.Trim() ?? string.Empty;
            if (orderNumber.Length > 50)
            {
                orderNumber = orderNumber[..50];
            }

            if (string.IsNullOrWhiteSpace(orderNumber) || !existingOrderNumbers.Add(orderNumber))
            {
                skippedDuplicates++;
                continue;
            }

            int? assigneeId = null;
            if (!string.IsNullOrWhiteSpace(archivedOrder.AssigneeName))
            {
                var name = Truncate(archivedOrder.AssigneeName.Trim(), 150);
                if (!assigneesByName.TryGetValue(name, out var assignee))
                {
                    assignee = new Assignee
                    {
                        Name = name,
                        Notes = string.IsNullOrWhiteSpace(archivedOrder.AssigneeNotes)
                            ? null
                            : Truncate(archivedOrder.AssigneeNotes.Trim(), 500)
                    };
                    db.Assignees.Add(assignee);
                    await db.SaveChangesAsync(cancellationToken);
                    assigneesByName[name] = assignee;
                    createdAssignees++;
                }

                assigneeId = assignee.Id;
            }

            int? equipmentId = null;
            if (!string.IsNullOrWhiteSpace(archivedOrder.EquipmentName))
            {
                var name = Truncate(archivedOrder.EquipmentName.Trim(), 150);
                if (!equipmentByName.TryGetValue(name, out var equipment))
                {
                    equipment = new Equipment
                    {
                        Name = name,
                        Notes = string.IsNullOrWhiteSpace(archivedOrder.EquipmentNotes)
                            ? null
                            : Truncate(archivedOrder.EquipmentNotes.Trim(), 500)
                    };
                    db.Equipment.Add(equipment);
                    await db.SaveChangesAsync(cancellationToken);
                    equipmentByName[name] = equipment;
                    createdEquipment++;
                }

                equipmentId = equipment.Id;
            }

            if (assigneeId is null && equipmentId is null)
            {
                if (!assigneesByName.TryGetValue(FallbackAssigneeName, out var fallbackAssignee))
                {
                    fallbackAssignee = new Assignee
                    {
                        Name = FallbackAssigneeName,
                        Notes = "Створено автоматично під час завантаження архівної відомості"
                    };
                    db.Assignees.Add(fallbackAssignee);
                    await db.SaveChangesAsync(cancellationToken);
                    assigneesByName[FallbackAssigneeName] = fallbackAssignee;
                    createdAssignees++;
                }

                assigneeId = fallbackAssignee.Id;
            }

            var createdAt = archivedOrder.CreatedAt == default
                ? timeProvider.GetLocalNow().DateTime
                : archivedOrder.CreatedAt;
            var closedAt = archivedOrder.ClosedAt == default
                ? createdAt
                : archivedOrder.ClosedAt;

            var newOrder = new RepairOrder
            {
                OrderNumber = orderNumber,
                Status = RepairOrderStatus.Closed,
                IsArchived = true,
                AssigneeId = assigneeId,
                EquipmentId = equipmentId,
                Description = string.IsNullOrWhiteSpace(archivedOrder.Description)
                    ? null
                    : Truncate(archivedOrder.Description.Trim(), 1000),
                CreatedAt = createdAt,
                ClosedAt = closedAt
            };

            foreach (var archivedItem in archivedOrder.Items ?? [])
            {
                if (archivedItem.Quantity <= 0m || string.IsNullOrWhiteSpace(archivedItem.MaterialName))
                {
                    continue;
                }

                var itemUnit = await ResolveOrCreateUnitAsync(
                    db,
                    archivedItem.ItemUnit,
                    unitById,
                    unitByShortName,
                    unitByName,
                    () => createdUnits++,
                    cancellationToken);

                var materialUnit = archivedItem.MaterialUnit is not null
                    ? await ResolveOrCreateUnitAsync(
                        db,
                        archivedItem.MaterialUnit,
                        unitById,
                        unitByShortName,
                        unitByName,
                        () => createdUnits++,
                        cancellationToken)
                    : itemUnit;

                var categoryName = string.IsNullOrWhiteSpace(archivedItem.CategoryName)
                    ? DefaultArchiveCategoryName
                    : Truncate(archivedItem.CategoryName.Trim(), 100);

                if (!categoriesByName.TryGetValue(categoryName, out var category))
                {
                    category = new Category
                    {
                        Name = categoryName,
                        ColorHex = NormalizeColorHex(archivedItem.CategoryColorHex),
                        SortOrder = ++maxCategorySortOrder
                    };
                    db.Categories.Add(category);
                    await db.SaveChangesAsync(cancellationToken);
                    categoriesByName[categoryName] = category;
                    createdCategories++;
                }

                var materialName = Truncate(archivedItem.MaterialName.Trim(), 200);
                Material resolvedMaterial;

                if (materialsByName.TryGetValue(materialName, out var existingMaterial)
                    && UnitConverter.AreCompatible(itemUnit.Id, existingMaterial.UnitId, unitById))
                {
                    resolvedMaterial = existingMaterial;
                }
                else
                {
                    var targetMaterialName = materialsByName.ContainsKey(materialName)
                        ? BuildUniqueMaterialName(materialName, materialsByName)
                        : materialName;

                    var targetMaterialUnitId = UnitConverter.AreCompatible(itemUnit.Id, materialUnit.Id, unitById)
                        ? materialUnit.Id
                        : itemUnit.Id;

                    resolvedMaterial = new Material
                    {
                        Name = targetMaterialName,
                        CategoryId = category.Id,
                        UnitId = targetMaterialUnitId,
                        Quantity = 0m
                    };
                    db.Materials.Add(resolvedMaterial);
                    await db.SaveChangesAsync(cancellationToken);
                    materialsByName[targetMaterialName] = resolvedMaterial;
                    createdMaterials++;
                }

                var roundedQuantity = itemUnit.Round(archivedItem.Quantity);
                if (roundedQuantity <= 0m)
                {
                    roundedQuantity = archivedItem.Quantity;
                }

                newOrder.Items.Add(new RepairOrderItem
                {
                    MaterialId = resolvedMaterial.Id,
                    UnitId = itemUnit.Id,
                    Quantity = roundedQuantity
                });
            }

            db.RepairOrders.Add(newOrder);
            importedOrders++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Result<ArchiveImportResultDto>.Ok(new ArchiveImportResultDto(
            importedOrders,
            skippedDuplicates,
            createdMaterials,
            createdCategories,
            createdUnits,
            createdEquipment,
            createdAssignees));
    }

    private static IQueryable<RepairOrder> BuildClosedRangeQuery(
        WarehouseDbContext db,
        ArchiveOrdersRangeRequest request)
    {
        var query = db.RepairOrders
            .Where(o => o.Status == RepairOrderStatus.Closed && o.ClosedAt != null);

        if (!request.IncludeAlreadyArchived)
        {
            query = query.Where(o => !o.IsArchived);
        }

        if (request.ClosedFrom is DateTime from)
        {
            var start = from.Date;
            query = query.Where(o => o.ClosedAt >= start);
        }

        if (request.ClosedTo is DateTime to)
        {
            var endExclusive = to.Date.AddDays(1);
            query = query.Where(o => o.ClosedAt < endExclusive);
        }

        return query;
    }

    private static ArchivedUnitSnapshot CreateUnitSnapshot(MeasurementUnit unit)
    {
        return new ArchivedUnitSnapshot(
            Name: unit.Name,
            ShortName: unit.ShortName,
            DecimalPlaces: unit.DecimalPlaces,
            FactorToBase: unit.FactorToBase,
            BaseUnitName: unit.BaseUnit?.Name,
            BaseUnitShortName: unit.BaseUnit?.ShortName,
            BaseUnitDecimalPlaces: unit.BaseUnit?.DecimalPlaces);
    }

    private static void TrackMissingUnit(
        ArchivedUnitSnapshot? snapshot,
        HashSet<string> existingShortNames,
        HashSet<string> existingNames,
        HashSet<string> missingUnits)
    {
        if (snapshot is null)
        {
            return;
        }

        var shortName = snapshot.ShortName?.Trim();
        var name = snapshot.Name?.Trim();
        if (string.IsNullOrWhiteSpace(shortName) && string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var exists = (!string.IsNullOrWhiteSpace(shortName) && existingShortNames.Contains(shortName))
            || (!string.IsNullOrWhiteSpace(name) && existingNames.Contains(name));

        if (!exists)
        {
            missingUnits.Add(shortName ?? name!);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.BaseUnitShortName) || !string.IsNullOrWhiteSpace(snapshot.BaseUnitName))
        {
            var baseShort = snapshot.BaseUnitShortName?.Trim();
            var baseName = snapshot.BaseUnitName?.Trim();
            var baseExists = (!string.IsNullOrWhiteSpace(baseShort) && existingShortNames.Contains(baseShort))
                || (!string.IsNullOrWhiteSpace(baseName) && existingNames.Contains(baseName));

            if (!baseExists)
            {
                missingUnits.Add(baseShort ?? baseName!);
            }
        }
    }

    private static async Task<MeasurementUnit> ResolveOrCreateUnitAsync(
        WarehouseDbContext db,
        ArchivedUnitSnapshot? snapshot,
        Dictionary<int, MeasurementUnit> unitById,
        Dictionary<string, MeasurementUnit> unitByShortName,
        Dictionary<string, MeasurementUnit> unitByName,
        Action onUnitCreated,
        CancellationToken cancellationToken)
    {
        var shortName = string.IsNullOrWhiteSpace(snapshot?.ShortName) ? "шт." : Truncate(snapshot.ShortName.Trim(), 20);
        var name = string.IsNullOrWhiteSpace(snapshot?.Name) ? shortName : Truncate(snapshot.Name.Trim(), 100);

        if (unitByShortName.TryGetValue(shortName, out var byShort))
        {
            return byShort;
        }

        if (unitByName.TryGetValue(name, out var byName))
        {
            return byName;
        }

        int? baseUnitId = null;
        if (!string.IsNullOrWhiteSpace(snapshot?.BaseUnitShortName) || !string.IsNullOrWhiteSpace(snapshot?.BaseUnitName))
        {
            var baseSnapshot = new ArchivedUnitSnapshot(
                Name: snapshot.BaseUnitName ?? snapshot.BaseUnitShortName ?? "Базова од.",
                ShortName: snapshot.BaseUnitShortName ?? snapshot.BaseUnitName ?? "од.",
                DecimalPlaces: Math.Clamp(snapshot.BaseUnitDecimalPlaces ?? 2, 0, 4),
                FactorToBase: 1m,
                BaseUnitName: null,
                BaseUnitShortName: null,
                BaseUnitDecimalPlaces: null);

            var baseUnit = await ResolveOrCreateUnitAsync(
                db,
                baseSnapshot,
                unitById,
                unitByShortName,
                unitByName,
                onUnitCreated,
                cancellationToken);

            baseUnitId = baseUnit.Id;
        }

        var uniqueShortName = EnsureUniqueKey(shortName, 20, unitByShortName);
        var uniqueName = EnsureUniqueKey(name, 100, unitByName);

        var created = new MeasurementUnit
        {
            Name = uniqueName,
            ShortName = uniqueShortName,
            DecimalPlaces = Math.Clamp(snapshot?.DecimalPlaces ?? 0, 0, 4),
            BaseUnitId = baseUnitId,
            FactorToBase = baseUnitId.HasValue && snapshot is { FactorToBase: > 0m }
                ? snapshot.FactorToBase
                : 1m
        };

        db.MeasurementUnits.Add(created);
        await db.SaveChangesAsync(cancellationToken);

        unitById[created.Id] = created;
        unitByShortName[created.ShortName] = created;
        unitByName[created.Name] = created;
        onUnitCreated();

        return created;
    }

    private static async Task<Result<RepairOrderArchiveFile>> ReadArchiveFileAsync(
        string archiveFilePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(archiveFilePath) || !File.Exists(archiveFilePath))
        {
            return Result<RepairOrderArchiveFile>.Fail(Error.NotFound("Файл архіву не знайдено."));
        }

        try
        {
            await using var fs = new FileStream(archiveFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var parsed = await JsonSerializer.DeserializeAsync<RepairOrderArchiveFile>(fs, JsonOptions, cancellationToken);
            if (parsed is null || parsed.Orders is null)
            {
                return Result<RepairOrderArchiveFile>.Fail(Error.BackupInvalid(
                    "Некоректний формат файлу архіву ремонтних відомостей."));
            }

            if (parsed.SchemaVersion != CurrentSchemaVersion)
            {
                return Result<RepairOrderArchiveFile>.Fail(Error.BackupInvalid(
                    $"Непідтримувана версія формату архіву: {parsed.SchemaVersion}."));
            }

            return Result<RepairOrderArchiveFile>.Ok(parsed);
        }
        catch (Exception ex)
        {
            return Result<RepairOrderArchiveFile>.Fail(Error.BackupInvalid(
                $"Не вдалося прочитати файл архіву: {ex.Message}"));
        }
    }

    private static string BuildUniqueMaterialName(string baseName, Dictionary<string, Material> existing)
    {
        var candidate = Truncate($"{baseName} (архів)", 200);
        if (!existing.ContainsKey(candidate))
        {
            return candidate;
        }

        for (var i = 2; i < 1000; i++)
        {
            var suffix = $" (архів {i})";
            var prefixMax = Math.Max(1, 200 - suffix.Length);
            var prefix = baseName.Length > prefixMax ? baseName[..prefixMax] : baseName;
            candidate = $"{prefix}{suffix}";
            if (!existing.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        return Truncate($"{baseName} ({Guid.NewGuid():N})", 200);
    }

    private static string EnsureUniqueKey<T>(string baseValue, int maxLength, Dictionary<string, T> existing)
    {
        var candidate = Truncate(baseValue, maxLength);
        if (!existing.ContainsKey(candidate))
        {
            return candidate;
        }

        for (var i = 2; i < 1000; i++)
        {
            var suffix = $"_{i}";
            var prefixMax = Math.Max(1, maxLength - suffix.Length);
            var prefix = baseValue.Length > prefixMax ? baseValue[..prefixMax] : baseValue;
            candidate = $"{prefix}{suffix}";
            if (!existing.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        return Truncate(Guid.NewGuid().ToString("N"), maxLength);
    }

    private static string NormalizeColorHex(string? colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            return DefaultArchiveCategoryColor;
        }

        var trimmed = colorHex.Trim();
        return HexColorRegex().IsMatch(trimmed) ? trimmed.ToUpperInvariant() : DefaultArchiveCategoryColor;
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    [GeneratedRegex("^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColorRegex();

    private sealed record RepairOrderArchiveFile(
        int SchemaVersion,
        DateTime ExportedAt,
        List<ArchivedRepairOrderRecord> Orders);

    private sealed record ArchivedRepairOrderRecord(
        string OrderNumber,
        DateTime CreatedAt,
        DateTime ClosedAt,
        string? Description,
        string? AssigneeName,
        string? AssigneeNotes,
        string? EquipmentName,
        string? EquipmentNotes,
        List<ArchivedRepairOrderItemRecord> Items);

    private sealed record ArchivedRepairOrderItemRecord(
        string MaterialName,
        string CategoryName,
        string CategoryColorHex,
        decimal Quantity,
        ArchivedUnitSnapshot ItemUnit,
        ArchivedUnitSnapshot? MaterialUnit);

    private sealed record ArchivedUnitSnapshot(
        string Name,
        string ShortName,
        int DecimalPlaces,
        decimal FactorToBase,
        string? BaseUnitName,
        string? BaseUnitShortName,
        int? BaseUnitDecimalPlaces);
}

