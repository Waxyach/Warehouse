using Warehouse.Core.Common;
using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Contracts.Analytics;

public sealed record AnalyticsSummaryDto(
    DateTime CurrentPeriodStart,
    DateTime CurrentPeriodEnd,
    DateTime PreviousPeriodStart,
    DateTime PreviousPeriodEnd,
    int CurrentOrderCount,
    int PreviousOrderCount,
    int OrderCountDelta,
    decimal? OrderCountPercentChange,
    int UniqueMaterialsUsedCount,
    int PreviousUniqueMaterialsUsedCount,
    int EquipmentInvolvedCount,
    int PreviousEquipmentInvolvedCount);

public sealed record MaterialConsumptionRowDto(
    int MaterialId,
    string MaterialName,
    int CategoryId,
    string CategoryName,
    string CategoryColorHex,
    string UnitShortName,
    int DecimalPlaces,
    decimal CurrentQuantity,
    decimal PreviousQuantity,
    decimal AbsoluteDelta,
    decimal? PercentDelta);

public sealed record DimensionConsumptionGroupDto(
    int? DimensionId,
    string DimensionName,
    int CurrentOrderCount,
    int PreviousOrderCount,
    IReadOnlyList<MaterialConsumptionRowDto> Materials);

public sealed record CategoryConsumptionGroupDto(
    int CategoryId,
    string CategoryName,
    string CategoryColorHex,
    int SortOrder,
    int UniqueMaterialsCount,
    IReadOnlyList<MaterialConsumptionRowDto> Materials);

public sealed record ConsumptionAnalyticsDto(
    AnalyticsSummaryDto Summary,
    IReadOnlyList<MaterialConsumptionRowDto> Materials,
    IReadOnlyList<DimensionConsumptionGroupDto> ByEquipment,
    IReadOnlyList<CategoryConsumptionGroupDto> ByCategory,
    IReadOnlyList<DimensionConsumptionGroupDto> ByAssignee);

public sealed record StockTransactionFilter(
    DateTime? DateFrom = null,
    DateTime? DateTo = null,
    int? MaterialId = null,
    StockOperationType? OperationType = null);

public sealed record StockTransactionDto(
    int Id,
    int MaterialId,
    string MaterialName,
    decimal DeltaQuantity,
    decimal BalanceAfter,
    string UnitShortName,
    StockOperationType OperationType,
    string OperationTypeLabel,
    int? RepairOrderId,
    string? RepairOrderNumber,
    string? Comment,
    DateTime CreatedAt);

public interface IAnalyticsService
{
    Task<Result<ConsumptionAnalyticsDto>> GetConsumptionAnalyticsAsync(
        DateTime periodStart,
        DateTime periodEnd,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockTransactionDto>> GetStockTransactionsAsync(
        StockTransactionFilter? filter = null,
        CancellationToken cancellationToken = default);
}

