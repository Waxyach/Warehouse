namespace Warehouse.Core.Domain.Enums;

public enum RepairOrderStatus
{
    Active = 0,
    Closed = 1
}

public static class RepairOrderStatusExtensions
{
    public static string ToUkrainianLabel(this RepairOrderStatus status) => status switch
    {
        RepairOrderStatus.Active => "Активна",
        RepairOrderStatus.Closed => "Закрита",
        _ => status.ToString()
    };
}

