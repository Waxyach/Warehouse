namespace Warehouse.Core.Domain.Entities;

public sealed class MeasurementUnit
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ShortName { get; set; } = string.Empty;

    public int DecimalPlaces { get; set; }

    public int? BaseUnitId { get; set; }

    public decimal FactorToBase { get; set; } = 1m;

    public MeasurementUnit? BaseUnit { get; set; }

    public ICollection<MeasurementUnit> DerivedUnits { get; set; } = [];

    public ICollection<Material> Materials { get; set; } = [];

    public ICollection<RepairOrderItem> RepairOrderItems { get; set; } = [];

    public decimal Round(decimal value) =>
        Math.Round(value, DecimalPlaces, MidpointRounding.AwayFromZero);
}

