using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Domain.Entities;

public sealed class RepairOrder
{
    public int Id { get; set; }

    public string OrderNumber { get; set; } = string.Empty;

    public RepairOrderStatus Status { get; set; } = RepairOrderStatus.Active;

    public int? AssigneeId { get; set; }

    public int? EquipmentId { get; set; }

    public string? Description { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public bool IsArchived { get; set; }

    public Assignee? Assignee { get; set; }

    public Equipment? Equipment { get; set; }

    public ICollection<RepairOrderItem> Items { get; set; } = [];
}

