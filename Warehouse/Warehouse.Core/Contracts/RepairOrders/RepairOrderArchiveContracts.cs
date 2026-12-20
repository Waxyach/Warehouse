using Warehouse.Core.Common;

namespace Warehouse.Core.Contracts.RepairOrders;

public sealed record ArchiveOrdersRangeRequest(
    DateTime? ClosedFrom = null,
    DateTime? ClosedTo = null,
    bool IncludeAlreadyArchived = false);

public sealed record ArchiveMoveResultDto(
    int MovedCount);

public sealed record ArchivePurgeResultDto(
    string ArchiveFilePath,
    string SafetyBackupFilePath,
    int ExportedOrdersCount,
    int ExportedItemsCount);

public sealed record ArchiveImportPreviewDto(
    string FilePath,
    int SchemaVersion,
    DateTime ExportedAt,
    int TotalOrdersInFile,
    int NewOrdersCount,
    int DuplicateOrdersCount,
    int TotalItemsInNewOrders,
    int MissingMaterialsCount,
    int MissingCategoriesCount,
    int MissingUnitsCount,
    int MissingEquipmentCount,
    int MissingAssigneesCount);

public sealed record ArchiveImportResultDto(
    int ImportedOrdersCount,
    int SkippedDuplicatesCount,
    int CreatedMaterialsCount,
    int CreatedCategoriesCount,
    int CreatedUnitsCount,
    int CreatedEquipmentCount,
    int CreatedAssigneesCount);

public interface IRepairOrderArchiveService
{
    Task<int> CountArchivableOrdersAsync(
        ArchiveOrdersRangeRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<ArchiveMoveResultDto>> MoveToArchiveAsync(
        ArchiveOrdersRangeRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<ArchivePurgeResultDto>> ExportAndPurgeAsync(
        ArchiveOrdersRangeRequest request,
        string archiveFilePath,
        string? safetyBackupDirectory = null,
        CancellationToken cancellationToken = default);

    Task<Result<ArchiveImportPreviewDto>> PreviewArchiveImportAsync(
        string archiveFilePath,
        CancellationToken cancellationToken = default);

    Task<Result<ArchiveImportResultDto>> ImportArchiveAsync(
        string archiveFilePath,
        CancellationToken cancellationToken = default);
}

