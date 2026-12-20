namespace Warehouse.Core.Common;

public enum ErrorCode
{
    Validation,
    NotFound,
    Duplicate,
    InUse,
    IncompatibleUnit,
    CyclicUnitReference,
    InsufficientStock,
    OrderAlreadyClosed,
    EmptyOrder,
    UndoConflict,
    BackupInvalid,
    Unexpected
}

