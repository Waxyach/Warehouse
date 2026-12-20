using Warehouse.Core.Common;

namespace Warehouse.Core.Contracts.Dictionaries;

public sealed record MeasurementUnitDto(
    int Id,
    string Name,
    string ShortName,
    int DecimalPlaces,
    int? BaseUnitId,
    string? BaseUnitName,
    string? BaseUnitShortName,
    decimal FactorToBase,
    int RootUnitId,
    int UsageCount,
    bool CanDelete);

public sealed record SaveMeasurementUnitRequest(
    string Name,
    string ShortName,
    int DecimalPlaces,
    int? BaseUnitId = null,
    decimal FactorToBase = 1m);

public sealed record CategoryDto(
    int Id,
    string Name,
    string ColorHex,
    int SortOrder,
    int MaterialCount,
    bool CanDelete);

public sealed record SaveCategoryRequest(
    string Name,
    string ColorHex,
    int? SortOrder = null);

public sealed record EquipmentDto(
    int Id,
    string Name,
    string? Notes,
    int RepairOrderCount,
    bool CanDelete);

public sealed record SaveEquipmentRequest(
    string Name,
    string? Notes = null);

public sealed record AssigneeDto(
    int Id,
    string Name,
    string? Notes,
    int RepairOrderCount,
    bool CanDelete);

public sealed record SaveAssigneeRequest(
    string Name,
    string? Notes = null);

public interface IDictionaryService
{
    Task<IReadOnlyList<MeasurementUnitDto>> GetUnitsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MeasurementUnitDto>> GetCompatibleUnitsAsync(int unitId, CancellationToken cancellationToken = default);
    Task<DeleteCheckResult> CanDeleteUnitAsync(int unitId, CancellationToken cancellationToken = default);
    Task<Result<MeasurementUnitDto>> CreateUnitAsync(SaveMeasurementUnitRequest request, CancellationToken cancellationToken = default);
    Task<Result<MeasurementUnitDto>> UpdateUnitAsync(int id, SaveMeasurementUnitRequest request, CancellationToken cancellationToken = default);
    Task<Result> DeleteUnitAsync(int id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default);
    Task<DeleteCheckResult> CanDeleteCategoryAsync(int categoryId, CancellationToken cancellationToken = default);
    Task<Result<CategoryDto>> CreateCategoryAsync(SaveCategoryRequest request, CancellationToken cancellationToken = default);
    Task<Result<CategoryDto>> UpdateCategoryAsync(int id, SaveCategoryRequest request, CancellationToken cancellationToken = default);
    Task<Result> ReorderCategoriesAsync(IReadOnlyList<int> orderedCategoryIds, CancellationToken cancellationToken = default);
    Task<Result> DeleteCategoryAsync(int id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EquipmentDto>> GetEquipmentAsync(CancellationToken cancellationToken = default);
    Task<DeleteCheckResult> CanDeleteEquipmentAsync(int equipmentId, CancellationToken cancellationToken = default);
    Task<Result<EquipmentDto>> CreateEquipmentAsync(SaveEquipmentRequest request, CancellationToken cancellationToken = default);
    Task<Result<EquipmentDto>> UpdateEquipmentAsync(int id, SaveEquipmentRequest request, CancellationToken cancellationToken = default);
    Task<Result> DeleteEquipmentAsync(int id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AssigneeDto>> GetAssigneesAsync(CancellationToken cancellationToken = default);
    Task<DeleteCheckResult> CanDeleteAssigneeAsync(int assigneeId, CancellationToken cancellationToken = default);
    Task<Result<AssigneeDto>> CreateAssigneeAsync(SaveAssigneeRequest request, CancellationToken cancellationToken = default);
    Task<Result<AssigneeDto>> UpdateAssigneeAsync(int id, SaveAssigneeRequest request, CancellationToken cancellationToken = default);
    Task<Result> DeleteAssigneeAsync(int id, CancellationToken cancellationToken = default);
}

