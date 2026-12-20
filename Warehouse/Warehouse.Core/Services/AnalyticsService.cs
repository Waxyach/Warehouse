using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;
using Warehouse.Core.Domain.Services;

namespace Warehouse.Core.Services;

public sealed class AnalyticsService(IDbContextFactory<WarehouseDbContext> dbContextFactory) : IAnalyticsService
{
    private const string NoEquipmentLabel = "Без прив'язки до техніки";
    private const string NoAssigneeLabel = "Не призначено";

    public async Task<Result<ConsumptionAnalyticsDto>> GetConsumptionAnalyticsAsync(
        DateTime periodStart,
        DateTime periodEnd,
        CancellationToken cancellationToken = default)
    {
        var currentStart = periodStart.Date;
        var currentEndDate = periodEnd.Date;

        if (currentEndDate < currentStart)
        {
            return Result<ConsumptionAnalyticsDto>.Fail(Error.Validation(
                "Кінцева дата періоду не може бути раніше початкової."));
        }

        var durationDays = (currentEndDate - currentStart).Days + 1;
        var currentEndExclusive = currentEndDate.AddDays(1);
        var previousStart = currentStart.AddDays(-durationDays);
        var previousEndDate = currentStart.AddDays(-1);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var unitMap = await db.MeasurementUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, cancellationToken);

        // Обидва періоди завантажуємо одним запитом, щоб уникнути зайвого звернення до БД.
        var closedOrders = await db.RepairOrders
            .AsNoTracking()
            .Where(o => o.Status == RepairOrderStatus.Closed
                        && o.ClosedAt != null
                        && o.ClosedAt >= previousStart
                        && o.ClosedAt < currentEndExclusive)
            .Include(o => o.Assignee)
            .Include(o => o.Equipment)
            .Include(o => o.Items)
                .ThenInclude(i => i.Material)
                    .ThenInclude(m => m.Category)
            .Include(o => o.Items)
                .ThenInclude(i => i.Material)
                    .ThenInclude(m => m.Unit)
            .ToListAsync(cancellationToken);

        var currentOrders = closedOrders.Where(o => o.ClosedAt!.Value >= currentStart).ToList();
        var previousOrders = closedOrders.Where(o => o.ClosedAt!.Value < currentStart).ToList();

        var currentOrderCount = currentOrders.Count;
        var previousOrderCount = previousOrders.Count;
        var orderCountDelta = currentOrderCount - previousOrderCount;
        var orderCountPercent = CalculatePercentChange(currentOrderCount, previousOrderCount);

        var currentUniqueMaterials = currentOrders.SelectMany(o => o.Items).Select(i => i.MaterialId).Distinct().Count();
        var previousUniqueMaterials = previousOrders.SelectMany(o => o.Items).Select(i => i.MaterialId).Distinct().Count();

        var currentEquipmentInvolved = currentOrders.Where(o => o.EquipmentId.HasValue).Select(o => o.EquipmentId!.Value).Distinct().Count();
        var previousEquipmentInvolved = previousOrders.Where(o => o.EquipmentId.HasValue).Select(o => o.EquipmentId!.Value).Distinct().Count();

        var summary = new AnalyticsSummaryDto(
            currentStart,
            currentEndDate,
            previousStart,
            previousEndDate,
            currentOrderCount,
            previousOrderCount,
            orderCountDelta,
            orderCountPercent,
            currentUniqueMaterials,
            previousUniqueMaterials,
            currentEquipmentInvolved,
            previousEquipmentInvolved);

        var allMaterialsTable = BuildMaterialRows(currentOrders, previousOrders, unitMap);

        var byEquipment = BuildDimensionGroups(
            currentOrders,
            previousOrders,
            o => (o.EquipmentId, o.Equipment?.Name ?? NoEquipmentLabel),
            unitMap);

        var byAssignee = BuildDimensionGroups(
            currentOrders,
            previousOrders,
            o => (o.AssigneeId, o.Assignee?.Name ?? NoAssigneeLabel),
            unitMap);

        var categorySortLookup = closedOrders
            .SelectMany(o => o.Items)
            .Select(i => i.Material.Category)
            .DistinctBy(c => c.Id)
            .ToDictionary(c => c.Id);

        var byCategory = allMaterialsTable
            .GroupBy(r => r.CategoryId)
            .Select(g =>
            {
                var cat = categorySortLookup[g.Key];
                var rows = g.OrderByDescending(r => r.CurrentQuantity)
                    .ThenBy(r => r.MaterialName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return new CategoryConsumptionGroupDto(
                    cat.Id,
                    cat.Name,
                    cat.ColorHex,
                    cat.SortOrder,
                    rows.Count(r => r.CurrentQuantity > 0m),
                    rows);
            })
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.CategoryName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Result<ConsumptionAnalyticsDto>.Ok(new ConsumptionAnalyticsDto(
            summary,
            allMaterialsTable,
            byEquipment,
            byCategory,
            byAssignee));
    }

    public async Task<IReadOnlyList<StockTransactionDto>> GetStockTransactionsAsync(
        StockTransactionFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = db.StockTransactions
            .AsNoTracking()
            .Include(t => t.Material)
            .Include(t => t.RepairOrder)
            .AsQueryable();

        if (filter?.DateFrom is DateTime dateFrom)
        {
            var start = dateFrom.Date;
            query = query.Where(t => t.CreatedAt >= start);
        }

        if (filter?.DateTo is DateTime dateTo)
        {
            var endExclusive = dateTo.Date.AddDays(1);
            query = query.Where(t => t.CreatedAt < endExclusive);
        }

        if (filter?.MaterialId is int materialId)
        {
            query = query.Where(t => t.MaterialId == materialId);
        }

        if (filter?.OperationType is StockOperationType opType)
        {
            query = query.Where(t => t.OperationType == opType);
        }

        var transactions = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .ToListAsync(cancellationToken);

        return transactions
            .Select(t => new StockTransactionDto(
                t.Id,
                t.MaterialId,
                t.Material.Name,
                t.DeltaQuantity,
                t.BalanceAfter,
                t.UnitShortName,
                t.OperationType,
                t.OperationType.ToUkrainianLabel(),
                t.RepairOrderId,
                t.RepairOrder?.OrderNumber,
                t.Comment,
                t.CreatedAt))
            .ToList();
    }

    private static IReadOnlyList<MaterialConsumptionRowDto> BuildMaterialRows(
        IEnumerable<RepairOrder> currentOrders,
        IEnumerable<RepairOrder> previousOrders,
        IReadOnlyDictionary<int, MeasurementUnit> unitMap)
    {
        var materialLookup = new Dictionary<int, Material>();
        var currentSums = new Dictionary<int, decimal>();
        var previousSums = new Dictionary<int, decimal>();

        Accumulate(currentOrders, currentSums, materialLookup, unitMap);
        Accumulate(previousOrders, previousSums, materialLookup, unitMap);

        var rows = new List<MaterialConsumptionRowDto>(materialLookup.Count);

        foreach (var (materialId, material) in materialLookup)
        {
            var curQty = material.Unit.Round(currentSums.GetValueOrDefault(materialId));
            var prevQty = material.Unit.Round(previousSums.GetValueOrDefault(materialId));
            var absDelta = material.Unit.Round(curQty - prevQty);
            var pctDelta = CalculatePercentChange(curQty, prevQty);

            rows.Add(new MaterialConsumptionRowDto(
                material.Id,
                material.Name,
                material.CategoryId,
                material.Category.Name,
                material.Category.ColorHex,
                material.Unit.ShortName,
                material.Unit.DecimalPlaces,
                curQty,
                prevQty,
                absDelta,
                pctDelta));
        }

        return rows
            .OrderByDescending(r => r.CurrentQuantity)
            .ThenByDescending(r => r.PreviousQuantity)
            .ThenBy(r => r.MaterialName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void Accumulate(
        IEnumerable<RepairOrder> orders,
        Dictionary<int, decimal> sums,
        Dictionary<int, Material> materialLookup,
        IReadOnlyDictionary<int, MeasurementUnit> unitMap)
    {
        foreach (var order in orders)
        {
            foreach (var item in order.Items)
            {
                materialLookup.TryAdd(item.MaterialId, item.Material);

                var converted = UnitConverter.Convert(
                    item.Quantity,
                    item.UnitId,
                    item.Material.UnitId,
                    unitMap,
                    roundToTargetPrecision: false);

                var qty = converted.IsSuccess ? converted.Value : item.Quantity;
                sums[item.MaterialId] = sums.GetValueOrDefault(item.MaterialId) + qty;
            }
        }
    }

    private static IReadOnlyList<DimensionConsumptionGroupDto> BuildDimensionGroups(
        IReadOnlyList<RepairOrder> currentOrders,
        IReadOnlyList<RepairOrder> previousOrders,
        Func<RepairOrder, (int? Id, string Name)> selector,
        IReadOnlyDictionary<int, MeasurementUnit> unitMap)
    {
        var currentGroups = currentOrders.GroupBy(o => selector(o).Id).ToDictionary(g => g.Key ?? -1, g => g.ToList());
        var previousGroups = previousOrders.GroupBy(o => selector(o).Id).ToDictionary(g => g.Key ?? -1, g => g.ToList());

        var allKeys = currentGroups.Keys.Union(previousGroups.Keys).ToList();
        var result = new List<DimensionConsumptionGroupDto>(allKeys.Count);

        foreach (var key in allKeys)
        {
            var cur = currentGroups.GetValueOrDefault(key) ?? [];
            var prev = previousGroups.GetValueOrDefault(key) ?? [];
            var sample = cur.FirstOrDefault() ?? prev.First();
            var (dimId, dimName) = selector(sample);

            var rows = BuildMaterialRows(cur, prev, unitMap);
            result.Add(new DimensionConsumptionGroupDto(dimId, dimName, cur.Count, prev.Count, rows));
        }

        return result
            .OrderByDescending(g => g.CurrentOrderCount)
            .ThenByDescending(g => g.PreviousOrderCount)
            .ThenBy(g => g.DimensionName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static decimal? CalculatePercentChange(decimal current, decimal previous)
    {
        if (previous == 0m)
        {
            return current == 0m ? 0m : null;
        }

        return Math.Round((current - previous) / previous * 100m, 1, MidpointRounding.AwayFromZero);
    }
}

