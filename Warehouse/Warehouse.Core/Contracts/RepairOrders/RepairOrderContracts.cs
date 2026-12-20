using Warehouse.Core.Common;
using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Contracts.RepairOrders;

public sealed record RepairOrderFilter(
    RepairOrderStatus? Status = null,
    DateTime? DateFrom = null,
    DateTime? DateTo = null,
    string? SearchText = null,
    bool? IsArchived = null);

public sealed record RepairOrderSummaryDto(
    int Id,
    string OrderNumber,
    RepairOrderStatus Status,
    string StatusLabel,
    int? AssigneeId,
    string? AssigneeName,
    int? EquipmentId,
    string? EquipmentName,
    string? Description,
    DateTime CreatedAt,
    DateTime? ClosedAt,
    int ItemCount,
    bool IsArchived = false);

public sealed record RepairOrderItemDto(
    int Id,
    int MaterialId,
    string MaterialName,
    string CategoryName,
    int UnitId,
    string UnitShortName,
    int UnitDecimalPlaces,
    decimal Quantity,
    int MaterialUnitId,
    string MaterialUnitShortName,
    decimal QuantityInMaterialUnit,
    decimal AvailableInMaterialUnit);

public sealed record RepairOrderDetailDto(
    int Id,
    string OrderNumber,
    RepairOrderStatus Status,
    string StatusLabel,
    int? AssigneeId,
    string? AssigneeName,
    int? EquipmentId,
    string? EquipmentName,
    string? Description,
    DateTime CreatedAt,
    DateTime? ClosedAt,
    IReadOnlyList<RepairOrderItemDto> Items,
    bool IsArchived = false);

public sealed record RepairOrderItemRequest(
    int MaterialId,
    int UnitId,
    decimal Quantity);

public sealed record SaveRepairOrderRequest(
    string OrderNumber,
    int? AssigneeId,
    int? EquipmentId,
    string? Description,
    IReadOnlyList<RepairOrderItemRequest> Items,
    string? AssigneeName = null,
    string? EquipmentName = null);

public sealed record StockAvailabilityCheckDto(
    bool IsSufficient,
    IReadOnlyList<StockShortageItem> Shortages);

public interface IRepairOrderService
{
    Task<IReadOnlyList<RepairOrderSummaryDto>> GetOrdersAsync(RepairOrderFilter? filter = null, CancellationToken cancellationToken = default);
    Task<RepairOrderDetailDto?> GetOrderByIdAsync(int id, CancellationToken cancellationToken = default);
    Task<string> GenerateNextOrderNumberAsync(CancellationToken cancellationToken = default);

    Task<Result<RepairOrderDetailDto>> CreateDraftAsync(SaveRepairOrderRequest request, CancellationToken cancellationToken = default);
    Task<Result<RepairOrderDetailDto>> UpdateDraftAsync(int id, SaveRepairOrderRequest request, CancellationToken cancellationToken = default);
    Task<Result> DeleteDraftAsync(int id, CancellationToken cancellationToken = default);

    Task<Result<StockAvailabilityCheckDto>> CheckShortagesAsync(int orderId, CancellationToken cancellationToken = default);
    Task<Result<StockAvailabilityCheckDto>> CheckShortagesAsync(IReadOnlyList<RepairOrderItemRequest> items, CancellationToken cancellationToken = default);
    Task<Result<RepairOrderDetailDto>> CloseOrderAsync(int orderId, CancellationToken cancellationToken = default);
    Task<Result<RepairOrderDetailDto>> UnarchiveOrderAsync(int orderId, CancellationToken cancellationToken = default);
}

