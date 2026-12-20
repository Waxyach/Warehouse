using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;
using Warehouse.Core.Domain.Services;

namespace Warehouse.Core.Services;

public sealed partial class RepairOrderService(
    IDbContextFactory<WarehouseDbContext> dbContextFactory,
    ISettingsService settingsService,
    TimeProvider timeProvider) : IRepairOrderService
{
    private const int MaxAssigneeNameLength = 150;
    private const int MaxEquipmentNameLength = 150;

    private sealed record ValidatedOrderData(
        Dictionary<int, MeasurementUnit> UnitMap,
        string? AssigneeName,
        string? EquipmentName);

    public async Task<IReadOnlyList<RepairOrderSummaryDto>> GetOrdersAsync(
        RepairOrderFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = db.RepairOrders
            .AsNoTracking()
            .Include(o => o.Assignee)
            .Include(o => o.Equipment)
            .Include(o => o.Items)
            .AsQueryable();

        if (filter?.Status is RepairOrderStatus status)
        {
            query = query.Where(o => o.Status == status);
        }

        if (filter?.IsArchived is bool isArchived)
        {
            query = query.Where(o => o.IsArchived == isArchived);
        }

        if (filter?.DateFrom is DateTime dateFrom)
        {
            var start = dateFrom.Date;
            query = query.Where(o => (o.ClosedAt ?? o.CreatedAt) >= start);
        }

        if (filter?.DateTo is DateTime dateTo)
        {
            var endExclusive = dateTo.Date.AddDays(1);
            query = query.Where(o => (o.ClosedAt ?? o.CreatedAt) < endExclusive);
        }

        var orders = await query.ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(filter?.SearchText))
        {
            var search = filter.SearchText.Trim();
            orders = orders
                .Where(o =>
                    o.OrderNumber.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (o.Assignee?.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (o.Equipment?.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (o.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToList();
        }

        return orders
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Select(o => new RepairOrderSummaryDto(
                o.Id,
                o.OrderNumber,
                o.Status,
                o.IsArchived ? "Архів" : o.Status.ToUkrainianLabel(),
                o.AssigneeId,
                o.Assignee?.Name,
                o.EquipmentId,
                o.Equipment?.Name,
                o.Description,
                o.CreatedAt,
                o.ClosedAt,
                o.Items.Count,
                o.IsArchived))
            .ToList();
    }

    public async Task<RepairOrderDetailDto?> GetOrderByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await LoadDetailAsync(db, id, cancellationToken);
    }

    public async Task<string> GenerateNextOrderNumberAsync(CancellationToken cancellationToken = default)
    {
        var year = timeProvider.GetLocalNow().Year;
        var rawPrefix = settingsService.Current.RepairOrderNumberPrefix?.Trim();
        var orderPrefix = string.IsNullOrWhiteSpace(rawPrefix) ? "РВ" : rawPrefix;
        var prefix = $"{orderPrefix}-{year}-";
        var regex = new Regex($"^{Regex.Escape(orderPrefix)}-(\\d{{4}})-(\\d+)$", RegexOptions.CultureInvariant);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var numbers = await db.RepairOrders
            .AsNoTracking()
            .Where(o => o.OrderNumber.StartsWith(prefix))
            .Select(o => o.OrderNumber)
            .ToListAsync(cancellationToken);

        var maxSeq = 0;
        foreach (var number in numbers)
        {
            var match = regex.Match(number);
            if (match.Success
                && int.TryParse(match.Groups[1].Value, out var numYear)
                && numYear == year
                && int.TryParse(match.Groups[2].Value, out var seq)
                && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }

        return $"{orderPrefix}-{year}-{maxSeq + 1:D4}";
    }

    public async Task<Result<RepairOrderDetailDto>> CreateDraftAsync(
        SaveRepairOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var orderNumber = string.IsNullOrWhiteSpace(request.OrderNumber)
            ? await GenerateNextOrderNumberAsync(cancellationToken)
            : request.OrderNumber.Trim();

        var validationResult = await ValidateOrderRequestAsync(db, existingOrderId: null, orderNumber, request, cancellationToken);
        if (validationResult.IsFailure)
        {
            return Result<RepairOrderDetailDto>.Fail(validationResult.Error!);
        }

        var validated = validationResult.Value;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var resolvedAssigneeId = await ResolveOrCreateAssigneeIdAsync(
            db, request.AssigneeId, validated.AssigneeName, cancellationToken);
        var resolvedEquipmentId = await ResolveOrCreateEquipmentIdAsync(
            db, request.EquipmentId, validated.EquipmentName, cancellationToken);

        var order = new RepairOrder
        {
            OrderNumber = orderNumber,
            Status = RepairOrderStatus.Active,
            AssigneeId = resolvedAssigneeId,
            EquipmentId = resolvedEquipmentId,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            CreatedAt = timeProvider.GetLocalNow().DateTime,
            ClosedAt = null
        };

        foreach (var item in request.Items)
        {
            var unit = validated.UnitMap[item.UnitId];
            order.Items.Add(new RepairOrderItem
            {
                MaterialId = item.MaterialId,
                UnitId = item.UnitId,
                Quantity = unit.Round(item.Quantity)
            });
        }

        db.RepairOrders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var detail = await LoadDetailAsync(db, order.Id, cancellationToken);
        return Result<RepairOrderDetailDto>.Ok(detail!);
    }

    public async Task<Result<RepairOrderDetailDto>> UpdateDraftAsync(
        int id,
        SaveRepairOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.RepairOrders
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (order is null)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.NotFound($"Ремонтну відомість (ID={id}) не знайдено."));
        }

        if (order.Status == RepairOrderStatus.Closed)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.OrderAlreadyClosed(
                $"Ремонтна відомість № {order.OrderNumber} вже закрита і не підлягає редагуванню."));
        }

        var orderNumber = request.OrderNumber?.Trim() ?? string.Empty;
        var validationResult = await ValidateOrderRequestAsync(db, id, orderNumber, request, cancellationToken);
        if (validationResult.IsFailure)
        {
            return Result<RepairOrderDetailDto>.Fail(validationResult.Error!);
        }

        var validated = validationResult.Value;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var resolvedAssigneeId = await ResolveOrCreateAssigneeIdAsync(
            db, request.AssigneeId, validated.AssigneeName, cancellationToken);
        var resolvedEquipmentId = await ResolveOrCreateEquipmentIdAsync(
            db, request.EquipmentId, validated.EquipmentName, cancellationToken);

        order.OrderNumber = orderNumber;
        order.AssigneeId = resolvedAssigneeId;
        order.EquipmentId = resolvedEquipmentId;
        order.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        db.RepairOrderItems.RemoveRange(order.Items);
        order.Items.Clear();

        foreach (var item in request.Items)
        {
            var unit = validated.UnitMap[item.UnitId];
            order.Items.Add(new RepairOrderItem
            {
                RepairOrderId = order.Id,
                MaterialId = item.MaterialId,
                UnitId = item.UnitId,
                Quantity = unit.Round(item.Quantity)
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var detail = await LoadDetailAsync(db, order.Id, cancellationToken);
        return Result<RepairOrderDetailDto>.Ok(detail!);
    }

    public async Task<Result> DeleteDraftAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.RepairOrders.FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (order is null)
        {
            return Result.Fail(Error.NotFound($"Ремонтну відомість (ID={id}) не знайдено."));
        }

        if (order.Status == RepairOrderStatus.Closed)
        {
            return Result.Fail(Error.OrderAlreadyClosed(
                $"Ремонтну відомість № {order.OrderNumber} вже закрито: видалення закритих відомостей заборонено."));
        }

        db.RepairOrders.Remove(order);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    public async Task<Result<StockAvailabilityCheckDto>> CheckShortagesAsync(
        int orderId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.RepairOrders
            .AsNoTracking()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);

        if (order is null)
        {
            return Result<StockAvailabilityCheckDto>.Fail(Error.NotFound($"Ремонтну відомість (ID={orderId}) не знайдено."));
        }

        var requests = order.Items
            .Select(i => new RepairOrderItemRequest(i.MaterialId, i.UnitId, i.Quantity))
            .ToList();

        return await EvaluateShortagesInternalAsync(db, requests, cancellationToken);
    }

    public async Task<Result<StockAvailabilityCheckDto>> CheckShortagesAsync(
        IReadOnlyList<RepairOrderItemRequest> items,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await EvaluateShortagesInternalAsync(db, items, cancellationToken);
    }

    public async Task<Result<RepairOrderDetailDto>> CloseOrderAsync(
        int orderId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var order = await db.RepairOrders
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);

        if (order is null)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.NotFound($"Ремонтну відомість (ID={orderId}) не знайдено."));
        }

        if (order.Status == RepairOrderStatus.Closed)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.OrderAlreadyClosed(
                $"Ремонтна відомість № {order.OrderNumber} вже закрита."));
        }

        if (order.AssigneeId is null && order.EquipmentId is null)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.Validation(
                "У ремонтній відомості необхідно вказати відповідального або техніку."));
        }

        if (order.Items.Count == 0)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.EmptyOrder(
                "Неможливо закрити порожню ремонтну відомість: додайте хоча б одну позицію матеріалу."));
        }

        var unitMap = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);
        var materialIds = order.Items.Select(i => i.MaterialId).Distinct().ToList();
        var materials = await db.Materials
            .Include(m => m.Unit)
            .Where(m => materialIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, cancellationToken);

        // Сумуємо точні значення до округлення, щоб уникнути накопичення похибки.
        var rawRequiredByMaterial = new Dictionary<int, decimal>();
        foreach (var item in order.Items)
        {
            if (!materials.TryGetValue(item.MaterialId, out var material))
            {
                await transaction.RollbackAsync(cancellationToken);
                return Result<RepairOrderDetailDto>.Fail(Error.NotFound($"Матеріал (ID={item.MaterialId}) не знайдено."));
            }

            if (item.Quantity <= 0m)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Result<RepairOrderDetailDto>.Fail(Error.Validation(
                    $"Кількість для матеріалу «{material.Name}» має бути більшою за нуль."));
            }

            var converted = UnitConverter.Convert(
                item.Quantity,
                item.UnitId,
                material.UnitId,
                unitMap,
                roundToTargetPrecision: false);

            if (converted.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Result<RepairOrderDetailDto>.Fail(converted.Error!);
            }

            rawRequiredByMaterial[material.Id] = rawRequiredByMaterial.GetValueOrDefault(material.Id) + converted.Value;
        }

        var shortages = new List<StockShortageItem>();
        var deductions = new Dictionary<int, decimal>();

        foreach (var (materialId, rawRequired) in rawRequiredByMaterial)
        {
            var material = materials[materialId];
            var requiredRounded = material.Unit.Round(rawRequired);
            deductions[materialId] = requiredRounded;

            if (material.Quantity < requiredRounded)
            {
                shortages.Add(new StockShortageItem(
                    material.Id,
                    material.Name,
                    material.Unit.ShortName,
                    requiredRounded,
                    material.Quantity,
                    material.Unit.Round(requiredRounded - material.Quantity)));
            }
        }

        if (shortages.Count > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<RepairOrderDetailDto>.Fail(Error.InsufficientStock(shortages));
        }

        var closedAt = timeProvider.GetLocalNow().DateTime;

        foreach (var (materialId, deduction) in deductions)
        {
            var material = materials[materialId];
            material.Quantity = material.Unit.Round(material.Quantity - deduction);

            db.StockTransactions.Add(new StockTransaction
            {
                MaterialId = material.Id,
                DeltaQuantity = -deduction,
                BalanceAfter = material.Quantity,
                UnitShortName = material.Unit.ShortName,
                OperationType = StockOperationType.RepairWriteOff,
                RepairOrderId = order.Id,
                Comment = $"Списання за відомістю № {order.OrderNumber}",
                CreatedAt = closedAt
            });
        }

        order.Status = RepairOrderStatus.Closed;
        order.ClosedAt = closedAt;

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var detail = await LoadDetailAsync(db, order.Id, cancellationToken);
        return Result<RepairOrderDetailDto>.Ok(detail!);
    }

    public async Task<Result<RepairOrderDetailDto>> UnarchiveOrderAsync(
        int orderId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.RepairOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.NotFound($"Ремонтну відомість (ID={orderId}) не знайдено."));
        }

        if (order.IsArchived)
        {
            order.IsArchived = false;
            await db.SaveChangesAsync(cancellationToken);
        }

        var detail = await LoadDetailAsync(db, order.Id, cancellationToken);
        return Result<RepairOrderDetailDto>.Ok(detail!);
    }

    private static async Task<Result<ValidatedOrderData>> ValidateOrderRequestAsync(
        WarehouseDbContext db,
        int? existingOrderId,
        string orderNumber,
        SaveRepairOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(orderNumber))
        {
            return Result<ValidatedOrderData>.Fail(Error.Validation("Номер ремонтної відомості є обов'язковим."));
        }

        if (orderNumber.Length > 50)
        {
            return Result<ValidatedOrderData>.Fail(Error.Validation("Номер ремонтної відомості не може перевищувати 50 символів."));
        }

        if (request.Description?.Trim() is { Length: > 1000 })
        {
            return Result<ValidatedOrderData>.Fail(Error.Validation("Опис робіт не може перевищувати 1000 символів."));
        }

        var trimmedAssigneeName = request.AssigneeName?.Trim();
        if (string.IsNullOrEmpty(trimmedAssigneeName))
        {
            trimmedAssigneeName = null;
        }

        var trimmedEquipmentName = request.EquipmentName?.Trim();
        if (string.IsNullOrEmpty(trimmedEquipmentName))
        {
            trimmedEquipmentName = null;
        }

        if (trimmedAssigneeName is { Length: > MaxAssigneeNameLength })
        {
            return Result<ValidatedOrderData>.Fail(Error.Validation(
                $"Назва відповідального не може перевищувати {MaxAssigneeNameLength} символів."));
        }

        if (trimmedEquipmentName is { Length: > MaxEquipmentNameLength })
        {
            return Result<ValidatedOrderData>.Fail(Error.Validation(
                $"Назва техніки не може перевищувати {MaxEquipmentNameLength} символів."));
        }

        var hasAssignee = trimmedAssigneeName is not null || request.AssigneeId.HasValue;
        var hasEquipment = trimmedEquipmentName is not null || request.EquipmentId.HasValue;

        if (!hasAssignee && !hasEquipment)
        {
            return Result<ValidatedOrderData>.Fail(Error.Validation(
                "Необхідно вказати хоча б один реквізит: відповідального або техніку."));
        }

        var existingNumbers = await db.RepairOrders
            .AsNoTracking()
            .Where(o => existingOrderId == null || o.Id != existingOrderId.Value)
            .Select(o => o.OrderNumber)
            .ToListAsync(cancellationToken);

        if (existingNumbers.Any(n => string.Equals(n, orderNumber, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<ValidatedOrderData>.Fail(Error.Duplicate(
                $"Ремонтна відомість з номером «{orderNumber}» вже існує."));
        }

        if (trimmedAssigneeName is null
            && request.AssigneeId.HasValue
            && !await db.Assignees.AnyAsync(a => a.Id == request.AssigneeId.Value, cancellationToken))
        {
            return Result<ValidatedOrderData>.Fail(Error.NotFound(
                $"Відповідального (ID={request.AssigneeId.Value}) не знайдено."));
        }

        if (trimmedEquipmentName is null
            && request.EquipmentId.HasValue
            && !await db.Equipment.AnyAsync(e => e.Id == request.EquipmentId.Value, cancellationToken))
        {
            return Result<ValidatedOrderData>.Fail(Error.NotFound(
                $"Техніку (ID={request.EquipmentId.Value}) не знайдено."));
        }

        var unitMap = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);

        if (request.Items is { Count: > 0 })
        {
            var materialIds = request.Items.Select(i => i.MaterialId).Distinct().ToList();
            var materials = await db.Materials
                .AsNoTracking()
                .Where(m => materialIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, cancellationToken);

            foreach (var item in request.Items)
            {
                if (!materials.TryGetValue(item.MaterialId, out var material))
                {
                    return Result<ValidatedOrderData>.Fail(Error.NotFound(
                        $"Матеріал (ID={item.MaterialId}) не знайдено."));
                }

                if (!unitMap.TryGetValue(item.UnitId, out var itemUnit))
                {
                    return Result<ValidatedOrderData>.Fail(Error.NotFound(
                        $"Одиницю вимірювання (ID={item.UnitId}) не знайдено."));
                }

                var roundedQty = itemUnit.Round(item.Quantity);
                if (roundedQty <= 0m)
                {
                    return Result<ValidatedOrderData>.Fail(Error.Validation(
                        $"Кількість для матеріалу «{material.Name}» має бути більшою за нуль."));
                }

                if (!UnitConverter.AreCompatible(item.UnitId, material.UnitId, unitMap))
                {
                    var materialUnit = unitMap[material.UnitId];
                    return Result<ValidatedOrderData>.Fail(Error.IncompatibleUnit(
                        $"Одиниця «{itemUnit.ShortName}» несумісна з одиницею зберігання «{materialUnit.ShortName}» матеріалу «{material.Name}»."));
                }
            }
        }

        return Result<ValidatedOrderData>.Ok(new ValidatedOrderData(unitMap, trimmedAssigneeName, trimmedEquipmentName));
    }

    private static async Task<int?> ResolveOrCreateAssigneeIdAsync(
        WarehouseDbContext db,
        int? assigneeId,
        string? trimmedAssigneeName,
        CancellationToken cancellationToken)
    {
        if (trimmedAssigneeName is null)
        {
            return assigneeId;
        }

        var existing = await db.Assignees
            .AsNoTracking()
            .Select(a => new { a.Id, a.Name })
            .ToListAsync(cancellationToken);

        var match = existing.FirstOrDefault(a =>
            string.Equals(a.Name, trimmedAssigneeName, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            return match.Id;
        }

        var created = new Assignee { Name = trimmedAssigneeName };
        db.Assignees.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        return created.Id;
    }

    private static async Task<int?> ResolveOrCreateEquipmentIdAsync(
        WarehouseDbContext db,
        int? equipmentId,
        string? trimmedEquipmentName,
        CancellationToken cancellationToken)
    {
        if (trimmedEquipmentName is null)
        {
            return equipmentId;
        }

        var existing = await db.Equipment
            .AsNoTracking()
            .Select(e => new { e.Id, e.Name })
            .ToListAsync(cancellationToken);

        var match = existing.FirstOrDefault(e =>
            string.Equals(e.Name, trimmedEquipmentName, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            return match.Id;
        }

        var created = new Equipment { Name = trimmedEquipmentName };
        db.Equipment.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        return created.Id;
    }

    private static async Task<Result<StockAvailabilityCheckDto>> EvaluateShortagesInternalAsync(
        WarehouseDbContext db,
        IReadOnlyList<RepairOrderItemRequest> items,
        CancellationToken cancellationToken)
    {
        if (items is null || items.Count == 0)
        {
            return Result<StockAvailabilityCheckDto>.Ok(new StockAvailabilityCheckDto(true, []));
        }

        var unitMap = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);
        var materialIds = items.Select(i => i.MaterialId).Distinct().ToList();
        var materials = await db.Materials
            .AsNoTracking()
            .Include(m => m.Unit)
            .Where(m => materialIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, cancellationToken);

        var rawRequiredByMaterial = new Dictionary<int, decimal>();

        foreach (var item in items)
        {
            if (!materials.TryGetValue(item.MaterialId, out var material))
            {
                return Result<StockAvailabilityCheckDto>.Fail(Error.NotFound($"Матеріал (ID={item.MaterialId}) не знайдено."));
            }

            if (item.Quantity <= 0m)
            {
                return Result<StockAvailabilityCheckDto>.Fail(Error.Validation(
                    $"Кількість для матеріалу «{material.Name}» має бути більшою за нуль."));
            }

            var converted = UnitConverter.Convert(
                item.Quantity,
                item.UnitId,
                material.UnitId,
                unitMap,
                roundToTargetPrecision: false);

            if (converted.IsFailure)
            {
                return Result<StockAvailabilityCheckDto>.Fail(converted.Error!);
            }

            rawRequiredByMaterial[material.Id] = rawRequiredByMaterial.GetValueOrDefault(material.Id) + converted.Value;
        }

        var shortages = new List<StockShortageItem>();
        foreach (var (materialId, rawRequired) in rawRequiredByMaterial)
        {
            var material = materials[materialId];
            var requiredRounded = material.Unit.Round(rawRequired);

            if (material.Quantity < requiredRounded)
            {
                shortages.Add(new StockShortageItem(
                    material.Id,
                    material.Name,
                    material.Unit.ShortName,
                    requiredRounded,
                    material.Quantity,
                    material.Unit.Round(requiredRounded - material.Quantity)));
            }
        }

        return Result<StockAvailabilityCheckDto>.Ok(new StockAvailabilityCheckDto(shortages.Count == 0, shortages));
    }

    private static async Task<RepairOrderDetailDto?> LoadDetailAsync(
        WarehouseDbContext db,
        int id,
        CancellationToken cancellationToken)
    {
        var order = await db.RepairOrders
            .AsNoTracking()
            .Include(o => o.Assignee)
            .Include(o => o.Equipment)
            .Include(o => o.Items)
                .ThenInclude(i => i.Material)
                    .ThenInclude(m => m.Category)
            .Include(o => o.Items)
                .ThenInclude(i => i.Material)
                    .ThenInclude(m => m.Unit)
            .Include(o => o.Items)
                .ThenInclude(i => i.Unit)
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (order is null)
        {
            return null;
        }

        var unitMap = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);

        var itemDtos = order.Items
            .OrderBy(i => i.Id)
            .Select(i =>
            {
                var converted = UnitConverter.Convert(
                    i.Quantity,
                    i.UnitId,
                    i.Material.UnitId,
                    unitMap,
                    roundToTargetPrecision: true);

                var qtyInMatUnit = converted.IsSuccess ? converted.Value : i.Quantity;

                return new RepairOrderItemDto(
                    i.Id,
                    i.MaterialId,
                    i.Material.Name,
                    i.Material.Category.Name,
                    i.UnitId,
                    i.Unit.ShortName,
                    i.Unit.DecimalPlaces,
                    i.Quantity,
                    i.Material.UnitId,
                    i.Material.Unit.ShortName,
                    qtyInMatUnit,
                    i.Material.Quantity);
            })
            .ToList();

        return new RepairOrderDetailDto(
            order.Id,
            order.OrderNumber,
            order.Status,
            order.IsArchived ? "Архів" : order.Status.ToUkrainianLabel(),
            order.AssigneeId,
            order.Assignee?.Name,
            order.EquipmentId,
            order.Equipment?.Name,
            order.Description,
            order.CreatedAt,
            order.ClosedAt,
            itemDtos,
            order.IsArchived);
    }
}

