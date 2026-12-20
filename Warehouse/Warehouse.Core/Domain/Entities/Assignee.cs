namespace Warehouse.Core.Domain.Entities;

public sealed class Assignee
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Notes { get; set; }

    public ICollection<RepairOrder> RepairOrders { get; set; } = [];
}

