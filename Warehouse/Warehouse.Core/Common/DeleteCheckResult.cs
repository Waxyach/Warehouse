namespace Warehouse.Core.Common;

public sealed record DeleteCheckResult(bool CanDelete, string? Reason = null)
{
    public static DeleteCheckResult Allowed() => new(true);

    public static DeleteCheckResult Blocked(string reason) => new(false, reason);
}

