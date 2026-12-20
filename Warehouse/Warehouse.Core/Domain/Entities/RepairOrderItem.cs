namespace Warehouse.Core.Domain.Entities;

public sealed class RepairOrderItem
{
    public int Id { get; set; }

    public int RepairOrderId { get; set; }

    public int MaterialId { get; set; }

    public int UnitId { get; set; }

    public decimal Quantity { get; set; }

    public RepairOrder RepairOrder { get; set; } = null!;

    public Material Material { get; set; } = null!;

    public MeasurementUnit Unit { get; set; } = null!;
}

