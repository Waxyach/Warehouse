using System.Globalization;

namespace Warehouse.Core.Common;

public sealed record Error(
    ErrorCode Code,
    string Message,
    IReadOnlyList<StockShortageItem>? Shortages = null)
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    public static Error Validation(string message) => new(ErrorCode.Validation, message);

    public static Error NotFound(string message) => new(ErrorCode.NotFound, message);

    public static Error Duplicate(string message) => new(ErrorCode.Duplicate, message);

    public static Error InUse(string message) => new(ErrorCode.InUse, message);

    public static Error IncompatibleUnit(string message) => new(ErrorCode.IncompatibleUnit, message);

    public static Error CyclicUnitReference(string message) => new(ErrorCode.CyclicUnitReference, message);

    public static Error OrderAlreadyClosed(string message) => new(ErrorCode.OrderAlreadyClosed, message);

    public static Error EmptyOrder(string message) => new(ErrorCode.EmptyOrder, message);

    public static Error UndoConflict(string message) => new(ErrorCode.UndoConflict, message);

    public static Error BackupInvalid(string message) => new(ErrorCode.BackupInvalid, message);

    public static Error Unexpected(string message) => new(ErrorCode.Unexpected, message);

    public static Error InsufficientStock(IReadOnlyList<StockShortageItem> shortages)
    {
        var details = string.Join(
            "; ",
            shortages.Select(s =>
                $"{s.MaterialName}: потрібно {s.RequiredQuantity.ToString("0.####", UkCulture)} {s.UnitShortName}, " +
                $"в наявності {s.AvailableQuantity.ToString("0.####", UkCulture)} {s.UnitShortName}, " +
                $"не вистачає {s.DeficitQuantity.ToString("0.####", UkCulture)} {s.UnitShortName}"));

        return new Error(
            ErrorCode.InsufficientStock,
            $"Недостатньо залишків на складі для закриття відомості: {details}.",
            shortages);
    }
}

