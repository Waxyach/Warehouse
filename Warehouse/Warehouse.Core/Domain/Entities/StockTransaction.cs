using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Domain.Entities;

public sealed class StockTransaction
{
    public int Id { get; set; }

    public int MaterialId { get; set; }

    public decimal DeltaQuantity { get; set; }

    public decimal BalanceAfter { get; set; }

    public string UnitShortName { get; set; } = string.Empty;

    public StockOperationType OperationType { get; set; }

    public int? RepairOrderId { get; set; }

    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; }

    public Material Material { get; set; } = null!;

    public RepairOrder? RepairOrder { get; set; }
}

