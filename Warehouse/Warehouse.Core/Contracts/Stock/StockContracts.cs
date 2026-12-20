using Warehouse.Core.Common;

namespace Warehouse.Core.Contracts.Stock;

public sealed record MaterialDto(
    int Id,
    string Name,
    decimal Quantity,
    int CategoryId,
    string CategoryName,
    string CategoryColorHex,
    int CategorySortOrder,
    int UnitId,
    string UnitName,
    string UnitShortName,
    int UnitDecimalPlaces,
    bool CanDelete);

public sealed record StockCategoryGroupDto(
    int CategoryId,
    string CategoryName,
    string CategoryColorHex,
    int SortOrder,
    IReadOnlyList<MaterialDto> Materials);

public sealed record StockFilter(
    string? SearchText = null,
    int? CategoryId = null,
    bool? IncludeEmptyCategories = null);

public sealed record CreateMaterialRequest(
    string Name,
    int CategoryId,
    int UnitId,
    decimal InitialQuantity = 0m);

public sealed record UpdateMaterialRequest(
    string Name,
    int CategoryId,
    int UnitId);

public interface IStockService
{
    Task<IReadOnlyList<StockCategoryGroupDto>> GetCatalogAsync(StockFilter? filter = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MaterialDto>> GetMaterialsAsync(StockFilter? filter = null, CancellationToken cancellationToken = default);
    Task<MaterialDto?> GetMaterialByIdAsync(int id, CancellationToken cancellationToken = default);
    Task<DeleteCheckResult> CanDeleteMaterialAsync(int id, CancellationToken cancellationToken = default);

    Task<Result<MaterialDto>> CreateMaterialAsync(CreateMaterialRequest request, CancellationToken cancellationToken = default);
    Task<Result<MaterialDto>> UpdateMaterialAsync(int id, UpdateMaterialRequest request, CancellationToken cancellationToken = default);
    Task<Result> DeleteMaterialAsync(int id, CancellationToken cancellationToken = default);

    Task<Result<MaterialDto>> AdjustQuantityAsync(int materialId, decimal newQuantity, string? comment = null, CancellationToken cancellationToken = default);
    Task<Result<MaterialDto>> AdjustQuantityByDeltaAsync(int materialId, decimal delta, string? comment = null, CancellationToken cancellationToken = default);
    Task<Result<int>> MoveMaterialsToCategoryAsync(IReadOnlyCollection<int> materialIds, int targetCategoryId, CancellationToken cancellationToken = default);

    Task<Result<decimal>> ConvertQuantityAsync(decimal quantity, int sourceUnitId, int targetUnitId, bool roundToTarget = true, CancellationToken cancellationToken = default);
}

public interface IStockUndoRedoService
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    int UndoCount { get; }
    int RedoCount { get; }
    string? UndoDescription { get; }
    string? RedoDescription { get; }

    event EventHandler? StateChanged;

    Task<Result<string>> UndoAsync(CancellationToken cancellationToken = default);
    Task<Result<string>> RedoAsync(CancellationToken cancellationToken = default);
    void Clear();
}

