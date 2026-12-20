namespace Warehouse.Core.Domain.Entities;

public sealed class Material
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public decimal Quantity { get; set; }

    public int CategoryId { get; set; }

    public int UnitId { get; set; }

    public Category Category { get; set; } = null!;

    public MeasurementUnit Unit { get; set; } = null!;

    public ICollection<RepairOrderItem> RepairOrderItems { get; set; } = [];

    public ICollection<StockTransaction> StockTransactions { get; set; } = [];
}

