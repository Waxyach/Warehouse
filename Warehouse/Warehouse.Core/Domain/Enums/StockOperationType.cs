namespace Warehouse.Core.Domain.Enums;

public enum StockOperationType
{
    InitialBalance = 0,
    Replenishment = 1,
    ManualAdjustment = 2,
    RepairWriteOff = 3,
    UndoRevert = 4,
    RedoReapply = 5
}

public static class StockOperationTypeExtensions
{
    public static string ToUkrainianLabel(this StockOperationType operationType) => operationType switch
    {
        StockOperationType.InitialBalance => "Початковий залишок",
        StockOperationType.Replenishment => "Надходження",
        StockOperationType.ManualAdjustment => "Коригування",
        StockOperationType.RepairWriteOff => "Списання за ремонтом",
        StockOperationType.UndoRevert => "Скасування дії (Undo)",
        StockOperationType.RedoReapply => "Повтор дії (Redo)",
        _ => operationType.ToString()
    };
}

