using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Services;

namespace Warehouse.Core.Services;

public sealed partial class DictionaryService(IDbContextFactory<WarehouseDbContext> dbContextFactory) : IDictionaryService
{
    [GeneratedRegex("^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$", RegexOptions.Compiled)]
    private static partial Regex ColorHexRegex();

    #region Одиниці вимірювання

    public async Task<IReadOnlyList<MeasurementUnitDto>> GetUnitsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var units = await db.MeasurementUnits.AsNoTracking().ToListAsync(cancellationToken);
        var unitMap = units.ToDictionary(u => u.Id);

        var materialCounts = await db.Materials.AsNoTracking()
            .GroupBy(m => m.UnitId)
            .Select(g => new { UnitId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UnitId, x => x.Count, cancellationToken);

        var orderItemCounts = await db.RepairOrderItems.AsNoTracking()
            .GroupBy(i => i.UnitId)
            .Select(g => new { UnitId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UnitId, x => x.Count, cancellationToken);

        var derivedCounts = units
            .Where(u => u.BaseUnitId.HasValue)
            .GroupBy(u => u.BaseUnitId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        return units
            .Select(u => MapUnit(u, unitMap, materialCounts, orderItemCounts, derivedCounts))
            .OrderBy(u => u.RootUnitId)
            .ThenBy(u => u.BaseUnitId.HasValue ? 1 : 0)
            .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<MeasurementUnitDto>> GetCompatibleUnitsAsync(int unitId, CancellationToken cancellationToken = default)
    {
        var allUnits = await GetUnitsAsync(cancellationToken);
        var target = allUnits.FirstOrDefault(u => u.Id == unitId);
        if (target is null)
        {
            return [];
        }

        return allUnits
            .Where(u => u.RootUnitId == target.RootUnitId)
            .OrderBy(u => u.Id == unitId ? 0 : 1)
            .ThenBy(u => u.BaseUnitId.HasValue ? 1 : 0)
            .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<DeleteCheckResult> CanDeleteUnitAsync(int unitId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await CheckUnitDeletableInternalAsync(db, unitId, cancellationToken);
    }

    public async Task<Result<MeasurementUnitDto>> CreateUnitAsync(
        SaveMeasurementUnitRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var shortName = request.ShortName?.Trim() ?? string.Empty;

        var validationError = ValidateUnitFields(name, shortName, request.DecimalPlaces, request.BaseUnitId, request.FactorToBase);
        if (validationError is not null)
        {
            return Result<MeasurementUnitDto>.Fail(validationError);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingUnits = await db.MeasurementUnits.AsNoTracking().ToListAsync(cancellationToken);

        if (existingUnits.Any(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<MeasurementUnitDto>.Fail(Error.Duplicate($"Одиниця вимірювання з назвою «{name}» вже існує."));
        }

        if (existingUnits.Any(u => string.Equals(u.ShortName, shortName, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<MeasurementUnitDto>.Fail(Error.Duplicate($"Одиниця вимірювання зі скороченням «{shortName}» вже існує."));
        }

        if (request.BaseUnitId.HasValue && existingUnits.All(u => u.Id != request.BaseUnitId.Value))
        {
            return Result<MeasurementUnitDto>.Fail(Error.NotFound($"Базову одиницю вимірювання (ID={request.BaseUnitId.Value}) не знайдено."));
        }

        var entity = new MeasurementUnit
        {
            Name = name,
            ShortName = shortName,
            DecimalPlaces = request.DecimalPlaces,
            BaseUnitId = request.BaseUnitId,
            FactorToBase = request.BaseUnitId.HasValue ? request.FactorToBase : 1m
        };

        db.MeasurementUnits.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        var allUnits = await GetUnitsAsync(cancellationToken);
        return Result<MeasurementUnitDto>.Ok(allUnits.First(u => u.Id == entity.Id));
    }

    public async Task<Result<MeasurementUnitDto>> UpdateUnitAsync(
        int id,
        SaveMeasurementUnitRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var shortName = request.ShortName?.Trim() ?? string.Empty;

        var validationError = ValidateUnitFields(name, shortName, request.DecimalPlaces, request.BaseUnitId, request.FactorToBase);
        if (validationError is not null)
        {
            return Result<MeasurementUnitDto>.Fail(validationError);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.MeasurementUnits.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result<MeasurementUnitDto>.Fail(Error.NotFound($"Одиницю вимірювання (ID={id}) не знайдено."));
        }

        var existingUnits = await db.MeasurementUnits.AsNoTracking().ToListAsync(cancellationToken);
        var unitMap = existingUnits.ToDictionary(u => u.Id);

        if (existingUnits.Any(u => u.Id != id && string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<MeasurementUnitDto>.Fail(Error.Duplicate($"Одиниця вимірювання з назвою «{name}» вже існує."));
        }

        if (existingUnits.Any(u => u.Id != id && string.Equals(u.ShortName, shortName, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<MeasurementUnitDto>.Fail(Error.Duplicate($"Одиниця вимірювання зі скороченням «{shortName}» вже існує."));
        }

        if (request.BaseUnitId.HasValue && !unitMap.ContainsKey(request.BaseUnitId.Value))
        {
            return Result<MeasurementUnitDto>.Fail(Error.NotFound($"Базову одиницю вимірювання (ID={request.BaseUnitId.Value}) не знайдено."));
        }

        if (UnitConverter.WouldCreateCycle(id, request.BaseUnitId, unitMap))
        {
            return Result<MeasurementUnitDto>.Fail(Error.CyclicUnitReference(
                "Неможливо встановити обрану базову одиницю: це створить циклічне посилання."));
        }

        // При зміні групи сумісності перевіряємо, чи не зламає це наявні ремонтні відомості.
        var proposedFactor = request.BaseUnitId.HasValue ? request.FactorToBase : 1m;
        if (entity.BaseUnitId != request.BaseUnitId)
        {
            var simulatedMap = existingUnits.ToDictionary(
                u => u.Id,
                u => u.Id == id
                    ? new MeasurementUnit
                    {
                        Id = u.Id,
                        Name = name,
                        ShortName = shortName,
                        DecimalPlaces = request.DecimalPlaces,
                        BaseUnitId = request.BaseUnitId,
                        FactorToBase = proposedFactor
                    }
                    : u);

            var oldRoot = UnitConverter.GetRootUnitId(id, unitMap);
            var newRoot = UnitConverter.GetRootUnitId(id, simulatedMap);
            if (oldRoot != newRoot)
            {
                // Збираємо саму одиницю та всі залежні від неї похідні.
                var affectedUnitIds = new HashSet<int> { id };
                var added = true;
                while (added)
                {
                    added = false;
                    foreach (var u in existingUnits)
                    {
                        if (u.BaseUnitId.HasValue
                            && affectedUnitIds.Contains(u.BaseUnitId.Value)
                            && affectedUnitIds.Add(u.Id))
                        {
                            added = true;
                        }
                    }
                }

                var relatedOrderItems = await db.RepairOrderItems
                    .AsNoTracking()
                    .Include(i => i.Material)
                    .Where(i => affectedUnitIds.Contains(i.UnitId) || affectedUnitIds.Contains(i.Material.UnitId))
                    .ToListAsync(cancellationToken);

                foreach (var item in relatedOrderItems)
                {
                    if (!UnitConverter.AreCompatible(item.UnitId, item.Material.UnitId, simulatedMap))
                    {
                        return Result<MeasurementUnitDto>.Fail(Error.IncompatibleUnit(
                            "Неможливо змінити базову одиницю: ця одиниця (або її похідні) вже використовується у ремонтних відомостях і зміна порушить сумісність."));
                    }
                }
            }
        }

        entity.Name = name;
        entity.ShortName = shortName;
        entity.DecimalPlaces = request.DecimalPlaces;
        entity.BaseUnitId = request.BaseUnitId;
        entity.FactorToBase = proposedFactor;

        await db.SaveChangesAsync(cancellationToken);

        var allUnits = await GetUnitsAsync(cancellationToken);
        return Result<MeasurementUnitDto>.Ok(allUnits.First(u => u.Id == entity.Id));
    }

    public async Task<Result> DeleteUnitAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.MeasurementUnits.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result.Fail(Error.NotFound($"Одиницю вимірювання (ID={id}) не знайдено."));
        }

        var check = await CheckUnitDeletableInternalAsync(db, id, cancellationToken);
        if (!check.CanDelete)
        {
            return Result.Fail(Error.InUse(check.Reason!));
        }

        db.MeasurementUnits.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    private static Error? ValidateUnitFields(
        string name,
        string shortName,
        int decimalPlaces,
        int? baseUnitId,
        decimal factorToBase)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Error.Validation("Назва одиниці вимірювання є обов'язковою.");
        }

        if (name.Length > 100)
        {
            return Error.Validation("Назва одиниці вимірювання не може перевищувати 100 символів.");
        }

        if (string.IsNullOrWhiteSpace(shortName))
        {
            return Error.Validation("Скорочена назва одиниці вимірювання є обов'язковою.");
        }

        if (shortName.Length > 20)
        {
            return Error.Validation("Скорочена назва одиниці вимірювання не може перевищувати 20 символів.");
        }

        if (decimalPlaces is < 0 or > 4)
        {
            return Error.Validation("Кількість знаків після коми має бути в діапазоні від 0 до 4.");
        }

        if (factorToBase <= 0m)
        {
            return Error.Validation("Коефіцієнт переведення має бути більшим за нуль.");
        }

        if (baseUnitId is null && factorToBase != 1m)
        {
            return Error.Validation("Для базової одиниці вимірювання коефіцієнт переведення має дорівнювати 1.");
        }

        return null;
    }

    private static async Task<DeleteCheckResult> CheckUnitDeletableInternalAsync(
        WarehouseDbContext db,
        int unitId,
        CancellationToken cancellationToken)
    {
        if (!await db.MeasurementUnits.AnyAsync(u => u.Id == unitId, cancellationToken))
        {
            return DeleteCheckResult.Blocked($"Одиницю вимірювання (ID={unitId}) не знайдено.");
        }

        var materialsCount = await db.Materials.CountAsync(m => m.UnitId == unitId, cancellationToken);
        if (materialsCount > 0)
        {
            return DeleteCheckResult.Blocked(
                $"Неможливо видалити одиницю вимірювання: вона використовується у {materialsCount} матеріалах на складі.");
        }

        var orderItemsCount = await db.RepairOrderItems.CountAsync(i => i.UnitId == unitId, cancellationToken);
        if (orderItemsCount > 0)
        {
            return DeleteCheckResult.Blocked(
                $"Неможливо видалити одиницю вимірювання: вона використовується у {orderItemsCount} позиціях ремонтних відомостей.");
        }

        var derivedCount = await db.MeasurementUnits.CountAsync(u => u.BaseUnitId == unitId, cancellationToken);
        if (derivedCount > 0)
        {
            return DeleteCheckResult.Blocked(
                $"Неможливо видалити одиницю вимірювання: вона є базовою для {derivedCount} похідних одиниць.");
        }

        return DeleteCheckResult.Allowed();
    }

    private static MeasurementUnitDto MapUnit(
        MeasurementUnit unit,
        IReadOnlyDictionary<int, MeasurementUnit> unitMap,
        IReadOnlyDictionary<int, int> materialCounts,
        IReadOnlyDictionary<int, int> orderItemCounts,
        IReadOnlyDictionary<int, int> derivedCounts)
    {
        var baseUnit = unit.BaseUnitId.HasValue && unitMap.TryGetValue(unit.BaseUnitId.Value, out var b) ? b : null;
        var usageCount = materialCounts.GetValueOrDefault(unit.Id)
            + orderItemCounts.GetValueOrDefault(unit.Id)
            + derivedCounts.GetValueOrDefault(unit.Id);

        return new MeasurementUnitDto(
            unit.Id,
            unit.Name,
            unit.ShortName,
            unit.DecimalPlaces,
            unit.BaseUnitId,
            baseUnit?.Name,
            baseUnit?.ShortName,
            unit.FactorToBase,
            UnitConverter.GetRootUnitId(unit.Id, unitMap),
            usageCount,
            usageCount == 0);
    }

    #endregion

    #region Категорії

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var categories = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);
        var materialCounts = await db.Materials.AsNoTracking()
            .GroupBy(m => m.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CategoryId, x => x.Count, cancellationToken);

        return categories
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                var count = materialCounts.GetValueOrDefault(c.Id);
                return new CategoryDto(c.Id, c.Name, c.ColorHex, c.SortOrder, count, count == 0);
            })
            .ToList();
    }

    public async Task<DeleteCheckResult> CanDeleteCategoryAsync(int categoryId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.Categories.AnyAsync(c => c.Id == categoryId, cancellationToken))
        {
            return DeleteCheckResult.Blocked($"Категорію (ID={categoryId}) не знайдено.");
        }

        var count = await db.Materials.CountAsync(m => m.CategoryId == categoryId, cancellationToken);
        return count > 0
            ? DeleteCheckResult.Blocked($"Неможливо видалити категорію: до неї прив'язано {count} матеріалів.")
            : DeleteCheckResult.Allowed();
    }

    public async Task<Result<CategoryDto>> CreateCategoryAsync(
        SaveCategoryRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var colorHex = request.ColorHex?.Trim().ToUpperInvariant() ?? string.Empty;

        var validationError = ValidateCategoryFields(name, colorHex, request.SortOrder);
        if (validationError is not null)
        {
            return Result<CategoryDto>.Fail(validationError);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await db.Categories.AsNoTracking().ToListAsync(cancellationToken);

        if (existing.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<CategoryDto>.Fail(Error.Duplicate($"Категорія з назвою «{name}» вже існує."));
        }

        var sortOrder = request.SortOrder ?? (existing.Count == 0 ? 0 : existing.Max(c => c.SortOrder) + 1);
        var entity = new Category
        {
            Name = name,
            ColorHex = colorHex,
            SortOrder = sortOrder
        };

        db.Categories.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        return Result<CategoryDto>.Ok(new CategoryDto(entity.Id, entity.Name, entity.ColorHex, entity.SortOrder, 0, true));
    }

    public async Task<Result<CategoryDto>> UpdateCategoryAsync(
        int id,
        SaveCategoryRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var colorHex = request.ColorHex?.Trim().ToUpperInvariant() ?? string.Empty;

        var validationError = ValidateCategoryFields(name, colorHex, request.SortOrder);
        if (validationError is not null)
        {
            return Result<CategoryDto>.Fail(validationError);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result<CategoryDto>.Fail(Error.NotFound($"Категорію (ID={id}) не знайдено."));
        }

        var existingNames = await db.Categories.AsNoTracking()
            .Where(c => c.Id != id)
            .Select(c => c.Name)
            .ToListAsync(cancellationToken);

        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<CategoryDto>.Fail(Error.Duplicate($"Категорія з назвою «{name}» вже існує."));
        }

        entity.Name = name;
        entity.ColorHex = colorHex;
        if (request.SortOrder.HasValue)
        {
            entity.SortOrder = request.SortOrder.Value;
        }

        await db.SaveChangesAsync(cancellationToken);

        var count = await db.Materials.CountAsync(m => m.CategoryId == id, cancellationToken);
        return Result<CategoryDto>.Ok(new CategoryDto(entity.Id, entity.Name, entity.ColorHex, entity.SortOrder, count, count == 0));
    }

    public async Task<Result> ReorderCategoriesAsync(
        IReadOnlyList<int> orderedCategoryIds,
        CancellationToken cancellationToken = default)
    {
        if (orderedCategoryIds is null || orderedCategoryIds.Count == 0)
        {
            return Result.Fail(Error.Validation("Список категорій для сортування порожній."));
        }

        if (orderedCategoryIds.Distinct().Count() != orderedCategoryIds.Count)
        {
            return Result.Fail(Error.Validation("Список ідентифікаторів категорій містить дублікати."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var categories = await db.Categories.ToDictionaryAsync(c => c.Id, cancellationToken);
        foreach (var categoryId in orderedCategoryIds)
        {
            if (!categories.ContainsKey(categoryId))
            {
                return Result.Fail(Error.NotFound($"Категорію (ID={categoryId}) не знайдено."));
            }
        }

        var orderIndex = 0;
        foreach (var categoryId in orderedCategoryIds)
        {
            categories[categoryId].SortOrder = orderIndex++;
        }

        // Якщо передано не всі категорії, решту впорядковуємо після зазначених
        var remaining = categories.Values
            .Where(c => !orderedCategoryIds.Contains(c.Id))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var cat in remaining)
        {
            cat.SortOrder = orderIndex++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result.Ok();
    }

    public async Task<Result> DeleteCategoryAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result.Fail(Error.NotFound($"Категорію (ID={id}) не знайдено."));
        }

        var count = await db.Materials.CountAsync(m => m.CategoryId == id, cancellationToken);
        if (count > 0)
        {
            return Result.Fail(Error.InUse($"Неможливо видалити категорію: до неї прив'язано {count} матеріалів."));
        }

        db.Categories.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    private static Error? ValidateCategoryFields(string name, string colorHex, int? sortOrder)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Error.Validation("Назва категорії є обов'язковою.");
        }

        if (name.Length > 100)
        {
            return Error.Validation("Назва категорії не може перевищувати 100 символів.");
        }

        if (!ColorHexRegex().IsMatch(colorHex))
        {
            return Error.Validation("Колір категорії має бути у форматі HEX (наприклад, #3B82F6).");
        }

        if (sortOrder is < 0)
        {
            return Error.Validation("Порядок відображення категорії не може бути від'ємним.");
        }

        return null;
    }

    #endregion

    #region Техніка

    public async Task<IReadOnlyList<EquipmentDto>> GetEquipmentAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var items = await db.Equipment.AsNoTracking().ToListAsync(cancellationToken);
        var orderCounts = await db.RepairOrders.AsNoTracking()
            .Where(o => o.EquipmentId.HasValue)
            .GroupBy(o => o.EquipmentId!.Value)
            .Select(g => new { EquipmentId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.EquipmentId, x => x.Count, cancellationToken);

        return items
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e =>
            {
                var count = orderCounts.GetValueOrDefault(e.Id);
                return new EquipmentDto(e.Id, e.Name, e.Notes, count, count == 0);
            })
            .ToList();
    }

    public async Task<DeleteCheckResult> CanDeleteEquipmentAsync(int equipmentId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.Equipment.AnyAsync(e => e.Id == equipmentId, cancellationToken))
        {
            return DeleteCheckResult.Blocked($"Запис техніки (ID={equipmentId}) не знайдено.");
        }

        var count = await db.RepairOrders.CountAsync(o => o.EquipmentId == equipmentId, cancellationToken);
        return count > 0
            ? DeleteCheckResult.Blocked($"Неможливо видалити техніку: вона вказана у {count} ремонтних відомостях.")
            : DeleteCheckResult.Allowed();
    }

    public async Task<Result<EquipmentDto>> CreateEquipmentAsync(
        SaveEquipmentRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<EquipmentDto>.Fail(Error.Validation("Назва техніки є обов'язковою."));
        }

        if (name.Length > 150)
        {
            return Result<EquipmentDto>.Fail(Error.Validation("Назва техніки не може перевищувати 150 символів."));
        }

        if (notes is { Length: > 500 })
        {
            return Result<EquipmentDto>.Fail(Error.Validation("Примітка для техніки не може перевищувати 500 символів."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingNames = await db.Equipment.AsNoTracking().Select(e => e.Name).ToListAsync(cancellationToken);
        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<EquipmentDto>.Fail(Error.Duplicate($"Техніка з назвою «{name}» вже існує."));
        }

        var entity = new Equipment { Name = name, Notes = notes };
        db.Equipment.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        return Result<EquipmentDto>.Ok(new EquipmentDto(entity.Id, entity.Name, entity.Notes, 0, true));
    }

    public async Task<Result<EquipmentDto>> UpdateEquipmentAsync(
        int id,
        SaveEquipmentRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<EquipmentDto>.Fail(Error.Validation("Назва техніки є обов'язковою."));
        }

        if (name.Length > 150)
        {
            return Result<EquipmentDto>.Fail(Error.Validation("Назва техніки не може перевищувати 150 символів."));
        }

        if (notes is { Length: > 500 })
        {
            return Result<EquipmentDto>.Fail(Error.Validation("Примітка для техніки не може перевищувати 500 символів."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Equipment.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result<EquipmentDto>.Fail(Error.NotFound($"Запис техніки (ID={id}) не знайдено."));
        }

        var existingNames = await db.Equipment.AsNoTracking()
            .Where(e => e.Id != id)
            .Select(e => e.Name)
            .ToListAsync(cancellationToken);

        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<EquipmentDto>.Fail(Error.Duplicate($"Техніка з назвою «{name}» вже існує."));
        }

        entity.Name = name;
        entity.Notes = notes;
        await db.SaveChangesAsync(cancellationToken);

        var count = await db.RepairOrders.CountAsync(o => o.EquipmentId == id, cancellationToken);
        return Result<EquipmentDto>.Ok(new EquipmentDto(entity.Id, entity.Name, entity.Notes, count, count == 0));
    }

    public async Task<Result> DeleteEquipmentAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Equipment.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result.Fail(Error.NotFound($"Запис техніки (ID={id}) не знайдено."));
        }

        var count = await db.RepairOrders.CountAsync(o => o.EquipmentId == id, cancellationToken);
        if (count > 0)
        {
            return Result.Fail(Error.InUse($"Неможливо видалити техніку: вона вказана у {count} ремонтних відомостях."));
        }

        db.Equipment.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    #endregion

    #region Відповідальні

    public async Task<IReadOnlyList<AssigneeDto>> GetAssigneesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var items = await db.Assignees.AsNoTracking().ToListAsync(cancellationToken);
        var orderCounts = await db.RepairOrders.AsNoTracking()
            .Where(o => o.AssigneeId.HasValue)
            .GroupBy(o => o.AssigneeId!.Value)
            .Select(g => new { AssigneeId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.AssigneeId, x => x.Count, cancellationToken);

        return items
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(a =>
            {
                var count = orderCounts.GetValueOrDefault(a.Id);
                return new AssigneeDto(a.Id, a.Name, a.Notes, count, count == 0);
            })
            .ToList();
    }

    public async Task<DeleteCheckResult> CanDeleteAssigneeAsync(int assigneeId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.Assignees.AnyAsync(a => a.Id == assigneeId, cancellationToken))
        {
            return DeleteCheckResult.Blocked($"Відповідального (ID={assigneeId}) не знайдено.");
        }

        var count = await db.RepairOrders.CountAsync(o => o.AssigneeId == assigneeId, cancellationToken);
        return count > 0
            ? DeleteCheckResult.Blocked($"Неможливо видалити відповідального: він вказаний у {count} ремонтних відомостях.")
            : DeleteCheckResult.Allowed();
    }

    public async Task<Result<AssigneeDto>> CreateAssigneeAsync(
        SaveAssigneeRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<AssigneeDto>.Fail(Error.Validation("Ім'я або назва бригади відповідального є обов'язковою."));
        }

        if (name.Length > 150)
        {
            return Result<AssigneeDto>.Fail(Error.Validation("Назва відповідального не може перевищувати 150 символів."));
        }

        if (notes is { Length: > 500 })
        {
            return Result<AssigneeDto>.Fail(Error.Validation("Примітка для відповідального не може перевищувати 500 символів."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingNames = await db.Assignees.AsNoTracking().Select(a => a.Name).ToListAsync(cancellationToken);
        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<AssigneeDto>.Fail(Error.Duplicate($"Відповідальний «{name}» вже існує."));
        }

        var entity = new Assignee { Name = name, Notes = notes };
        db.Assignees.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        return Result<AssigneeDto>.Ok(new AssigneeDto(entity.Id, entity.Name, entity.Notes, 0, true));
    }

    public async Task<Result<AssigneeDto>> UpdateAssigneeAsync(
        int id,
        SaveAssigneeRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<AssigneeDto>.Fail(Error.Validation("Ім'я або назва бригади відповідального є обов'язковою."));
        }

        if (name.Length > 150)
        {
            return Result<AssigneeDto>.Fail(Error.Validation("Назва відповідального не може перевищувати 150 символів."));
        }

        if (notes is { Length: > 500 })
        {
            return Result<AssigneeDto>.Fail(Error.Validation("Примітка для відповідального не може перевищувати 500 символів."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Assignees.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result<AssigneeDto>.Fail(Error.NotFound($"Відповідального (ID={id}) не знайдено."));
        }

        var existingNames = await db.Assignees.AsNoTracking()
            .Where(a => a.Id != id)
            .Select(a => a.Name)
            .ToListAsync(cancellationToken);

        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<AssigneeDto>.Fail(Error.Duplicate($"Відповідальний «{name}» вже існує."));
        }

        entity.Name = name;
        entity.Notes = notes;
        await db.SaveChangesAsync(cancellationToken);

        var count = await db.RepairOrders.CountAsync(o => o.AssigneeId == id, cancellationToken);
        return Result<AssigneeDto>.Ok(new AssigneeDto(entity.Id, entity.Name, entity.Notes, count, count == 0));
    }

    public async Task<Result> DeleteAssigneeAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Assignees.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result.Fail(Error.NotFound($"Відповідального (ID={id}) не знайдено."));
        }

        var count = await db.RepairOrders.CountAsync(o => o.AssigneeId == id, cancellationToken);
        if (count > 0)
        {
            return Result.Fail(Error.InUse($"Неможливо видалити відповідального: він вказаний у {count} ремонтних відомостях."));
        }

        db.Assignees.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    #endregion
}

