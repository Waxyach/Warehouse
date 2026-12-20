using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;
using Warehouse.Core.Domain.Services;

namespace Warehouse.Core.Services;

public sealed class StockService(
    IDbContextFactory<WarehouseDbContext> dbContextFactory,
    StockUndoRedoService undoRedoService,
    TimeProvider timeProvider) : IStockService
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    public async Task<IReadOnlyList<StockCategoryGroupDto>> GetCatalogAsync(
        StockFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var categoriesQuery = db.Categories.AsNoTracking();
        if (filter?.CategoryId is int catId)
        {
            categoriesQuery = categoriesQuery.Where(c => c.Id == catId);
        }

        var categories = (await categoriesQuery.ToListAsync(cancellationToken))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var materials = await GetMaterialsInternalAsync(db, filter, cancellationToken);
        var materialsByCategory = materials.GroupBy(m => m.CategoryId).ToDictionary(g => g.Key, g => g.ToList());

        var hasSearchOrFilter = !string.IsNullOrWhiteSpace(filter?.SearchText);
        var includeEmpty = filter?.IncludeEmptyCategories ?? !hasSearchOrFilter;

        var result = new List<StockCategoryGroupDto>(categories.Count);
        foreach (var category in categories)
        {
            var catMaterials = materialsByCategory.GetValueOrDefault(category.Id) ?? [];
            if (!includeEmpty && catMaterials.Count == 0)
            {
                continue;
            }

            result.Add(new StockCategoryGroupDto(
                category.Id,
                category.Name,
                category.ColorHex,
                category.SortOrder,
                catMaterials));
        }

        return result;
    }

    public async Task<IReadOnlyList<MaterialDto>> GetMaterialsAsync(
        StockFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await GetMaterialsInternalAsync(db, filter, cancellationToken);
    }

    public async Task<MaterialDto?> GetMaterialByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var material = await db.Materials
            .AsNoTracking()
            .Include(m => m.Category)
            .Include(m => m.Unit)
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

        if (material is null)
        {
            return null;
        }

        var usedInOrders = await db.RepairOrderItems.AnyAsync(i => i.MaterialId == id, cancellationToken);
        return MapMaterial(material, !usedInOrders);
    }

    public async Task<DeleteCheckResult> CanDeleteMaterialAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.Materials.AnyAsync(m => m.Id == id, cancellationToken))
        {
            return DeleteCheckResult.Blocked($"Матеріал (ID={id}) не знайдено.");
        }

        var orderItemCount = await db.RepairOrderItems.CountAsync(i => i.MaterialId == id, cancellationToken);
        return orderItemCount > 0
            ? DeleteCheckResult.Blocked($"Неможливо видалити матеріал: він використовується у {orderItemCount} позиціях ремонтних відомостей.")
            : DeleteCheckResult.Allowed();
    }

    public async Task<Result<MaterialDto>> CreateMaterialAsync(
        CreateMaterialRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<MaterialDto>.Fail(Error.Validation("Назва матеріалу є обов'язковою."));
        }

        if (name.Length > 200)
        {
            return Result<MaterialDto>.Fail(Error.Validation("Назва матеріалу не може перевищувати 200 символів."));
        }

        if (request.InitialQuantity < 0m)
        {
            return Result<MaterialDto>.Fail(Error.Validation("Початковий залишок матеріалу не може бути від'ємним."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingNames = await db.Materials.AsNoTracking().Select(m => m.Name).ToListAsync(cancellationToken);
        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<MaterialDto>.Fail(Error.Duplicate($"Матеріал з назвою «{name}» вже існує на складі."));
        }

        var category = await db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CategoryId, cancellationToken);
        if (category is null)
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Категорію (ID={request.CategoryId}) не знайдено."));
        }

        var unit = await db.MeasurementUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UnitId, cancellationToken);
        if (unit is null)
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Одиницю вимірювання (ID={request.UnitId}) не знайдено."));
        }

        var roundedQty = unit.Round(request.InitialQuantity);
        var entity = new Material
        {
            Name = name,
            CategoryId = category.Id,
            UnitId = unit.Id,
            Quantity = roundedQty
        };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Materials.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        if (roundedQty > 0m)
        {
            db.StockTransactions.Add(new StockTransaction
            {
                MaterialId = entity.Id,
                DeltaQuantity = roundedQty,
                BalanceAfter = roundedQty,
                UnitShortName = unit.ShortName,
                OperationType = StockOperationType.InitialBalance,
                Comment = "Початковий залишок при створенні матеріалу",
                CreatedAt = timeProvider.GetLocalNow().DateTime
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        entity.Category = category;
        entity.Unit = unit;
        return Result<MaterialDto>.Ok(MapMaterial(entity, canDelete: true));
    }

    public async Task<Result<MaterialDto>> UpdateMaterialAsync(
        int id,
        UpdateMaterialRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<MaterialDto>.Fail(Error.Validation("Назва матеріалу є обов'язковою."));
        }

        if (name.Length > 200)
        {
            return Result<MaterialDto>.Fail(Error.Validation("Назва матеріалу не може перевищувати 200 символів."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Materials
            .Include(m => m.Category)
            .Include(m => m.Unit)
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

        if (entity is null)
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Матеріал (ID={id}) не знайдено."));
        }

        var existingNames = await db.Materials.AsNoTracking()
            .Where(m => m.Id != id)
            .Select(m => m.Name)
            .ToListAsync(cancellationToken);

        if (existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<MaterialDto>.Fail(Error.Duplicate($"Матеріал з назвою «{name}» вже існує на складі."));
        }

        var category = await db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CategoryId, cancellationToken);
        if (category is null)
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Категорію (ID={request.CategoryId}) не знайдено."));
        }

        var allUnits = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);
        if (!allUnits.TryGetValue(request.UnitId, out var newUnit))
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Одиницю вимірювання (ID={request.UnitId}) не знайдено."));
        }

        var usedInOrders = await db.RepairOrderItems.AnyAsync(i => i.MaterialId == id, cancellationToken);

        if (entity.UnitId != request.UnitId)
        {
            if (UnitConverter.AreCompatible(entity.UnitId, request.UnitId, allUnits))
            {
                var converted = UnitConverter.Convert(
                    entity.Quantity,
                    entity.UnitId,
                    request.UnitId,
                    allUnits,
                    roundToTargetPrecision: true);

                if (converted.IsFailure)
                {
                    return Result<MaterialDto>.Fail(converted.Error!);
                }

                entity.Quantity = converted.Value;
                entity.UnitId = request.UnitId;
            }
            else
            {
                // Зміну на несумісну одиницю дозволяємо лише за нульового залишку й без згадок у відомостях.
                if (entity.Quantity > 0m || usedInOrders)
                {
                    return Result<MaterialDto>.Fail(Error.IncompatibleUnit(
                        $"Неможливо змінити одиницю вимірювання матеріалу «{entity.Name}» з «{entity.Unit.ShortName}» на несумісну «{newUnit.ShortName}», " +
                        "оскільки матеріал має ненульовий залишок або вже використовується у ремонтних відомостях."));
                }

                entity.UnitId = request.UnitId;
                entity.Quantity = 0m;
            }
        }

        entity.Name = name;
        entity.CategoryId = category.Id;

        await db.SaveChangesAsync(cancellationToken);

        entity.Category = category;
        entity.Unit = newUnit;
        return Result<MaterialDto>.Ok(MapMaterial(entity, !usedInOrders));
    }

    public async Task<Result> DeleteMaterialAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Materials.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (entity is null)
        {
            return Result.Fail(Error.NotFound($"Матеріал (ID={id}) не знайдено."));
        }

        var orderItemCount = await db.RepairOrderItems.CountAsync(i => i.MaterialId == id, cancellationToken);
        if (orderItemCount > 0)
        {
            return Result.Fail(Error.InUse(
                $"Неможливо видалити матеріал: він використовується у {orderItemCount} позиціях ремонтних відомостей."));
        }

        db.Materials.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    public async Task<Result<MaterialDto>> AdjustQuantityAsync(
        int materialId,
        decimal newQuantity,
        string? comment = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var material = await db.Materials
            .Include(m => m.Category)
            .Include(m => m.Unit)
            .FirstOrDefaultAsync(m => m.Id == materialId, cancellationToken);

        if (material is null)
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Матеріал (ID={materialId}) не знайдено."));
        }

        var roundedTarget = material.Unit.Round(newQuantity);
        if (roundedTarget < 0m)
        {
            return Result<MaterialDto>.Fail(Error.Validation("Залишок матеріалу на складі не може бути від'ємним."));
        }

        var previousQuantity = material.Quantity;
        var delta = roundedTarget - previousQuantity;
        var usedInOrders = await db.RepairOrderItems.AnyAsync(i => i.MaterialId == materialId, cancellationToken);

        if (delta == 0m)
        {
            return Result<MaterialDto>.Ok(MapMaterial(material, !usedInOrders));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        material.Quantity = roundedTarget;

        db.StockTransactions.Add(new StockTransaction
        {
            MaterialId = material.Id,
            DeltaQuantity = delta,
            BalanceAfter = roundedTarget,
            UnitShortName = material.Unit.ShortName,
            OperationType = delta > 0m ? StockOperationType.Replenishment : StockOperationType.ManualAdjustment,
            Comment = string.IsNullOrWhiteSpace(comment) ? "Швидке коригування залишку" : comment.Trim(),
            CreatedAt = timeProvider.GetLocalNow().DateTime
        });

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var description =
            $"Зміна залишку «{material.Name}»: {previousQuantity.ToString("0.####", UkCulture)} → {roundedTarget.ToString("0.####", UkCulture)} {material.Unit.ShortName}";

        undoRedoService.Push(new QuantityChangeUndoEntry(
            material.Id,
            material.Name,
            material.UnitId,
            material.Unit.ShortName,
            previousQuantity,
            roundedTarget,
            description));

        return Result<MaterialDto>.Ok(MapMaterial(material, !usedInOrders));
    }

    public async Task<Result<MaterialDto>> AdjustQuantityByDeltaAsync(
        int materialId,
        decimal delta,
        string? comment = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var current = await db.Materials.AsNoTracking()
            .Where(m => m.Id == materialId)
            .Select(m => new { m.Quantity })
            .FirstOrDefaultAsync(cancellationToken);

        if (current is null)
        {
            return Result<MaterialDto>.Fail(Error.NotFound($"Матеріал (ID={materialId}) не знайдено."));
        }

        return await AdjustQuantityAsync(materialId, current.Quantity + delta, comment, cancellationToken);
    }

    public async Task<Result<int>> MoveMaterialsToCategoryAsync(
        IReadOnlyCollection<int> materialIds,
        int targetCategoryId,
        CancellationToken cancellationToken = default)
    {
        if (materialIds is null || materialIds.Count == 0)
        {
            return Result<int>.Fail(Error.Validation("Оберіть хоча б один матеріал для перенесення."));
        }

        var distinctIds = materialIds.Distinct().ToList();

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var targetCategory = await db.Categories.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == targetCategoryId, cancellationToken);

        if (targetCategory is null)
        {
            return Result<int>.Fail(Error.NotFound($"Цільову категорію (ID={targetCategoryId}) не знайдено."));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var materials = await db.Materials
            .Where(m => distinctIds.Contains(m.Id))
            .ToListAsync(cancellationToken);

        if (materials.Count != distinctIds.Count)
        {
            return Result<int>.Fail(Error.NotFound("Один або кілька обраних матеріалів не знайдено."));
        }

        var moves = new List<CategoryMoveItem>();
        foreach (var material in materials)
        {
            if (material.CategoryId == targetCategoryId)
            {
                continue;
            }

            moves.Add(new CategoryMoveItem(material.Id, material.CategoryId, targetCategoryId));
            material.CategoryId = targetCategoryId;
        }

        if (moves.Count == 0)
        {
            return Result<int>.Ok(0);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var description = $"Перенесення матеріалів ({moves.Count} шт.) до категорії «{targetCategory.Name}»";
        undoRedoService.Push(new CategoryMoveUndoEntry(moves, description));

        return Result<int>.Ok(moves.Count);
    }

    public async Task<Result<decimal>> ConvertQuantityAsync(
        decimal quantity,
        int sourceUnitId,
        int targetUnitId,
        bool roundToTarget = true,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var units = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);
        return UnitConverter.Convert(quantity, sourceUnitId, targetUnitId, units, roundToTarget);
    }

    private static async Task<IReadOnlyList<MaterialDto>> GetMaterialsInternalAsync(
        WarehouseDbContext db,
        StockFilter? filter,
        CancellationToken cancellationToken)
    {
        var query = db.Materials
            .AsNoTracking()
            .Include(m => m.Category)
            .Include(m => m.Unit)
            .AsQueryable();

        if (filter?.CategoryId is int catId)
        {
            query = query.Where(m => m.CategoryId == catId);
        }

        var list = await query.ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(filter?.SearchText))
        {
            var search = filter.SearchText.Trim();
            list = list
                .Where(m => m.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                            || m.Category.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var usedMaterialIds = await db.RepairOrderItems
            .AsNoTracking()
            .Select(i => i.MaterialId)
            .Distinct()
            .ToHashSetAsync(cancellationToken);

        return list
            .OrderBy(m => m.Category.SortOrder)
            .ThenBy(m => m.Category.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => MapMaterial(m, !usedMaterialIds.Contains(m.Id)))
            .ToList();
    }

    private static MaterialDto MapMaterial(Material material, bool canDelete) =>
        new(
            material.Id,
            material.Name,
            material.Quantity,
            material.CategoryId,
            material.Category.Name,
            material.Category.ColorHex,
            material.Category.SortOrder,
            material.UnitId,
            material.Unit.Name,
            material.Unit.ShortName,
            material.Unit.DecimalPlaces,
            canDelete);
}

