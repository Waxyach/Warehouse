namespace Warehouse.Core.Common;

public sealed record StockShortageItem(
    int MaterialId,
    string MaterialName,
    string UnitShortName,
    decimal RequiredQuantity,
    decimal AvailableQuantity,
    decimal DeficitQuantity);

