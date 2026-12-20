using Warehouse.Core.Common;

namespace Warehouse.Core.Contracts.Import;

public enum ExcelImportMode
{
    ReplaceStock = 0,
    AppendToExisting = 1
}

public enum ImportWarningSeverity
{
    Info = 0,
    Warning = 1
}

public sealed record ExcelImportOptions(
    ExcelImportMode Mode = ExcelImportMode.AppendToExisting,
    bool MergeDuplicatesInCategory = false,
    bool UseAppColorPalette = true);

public sealed record ExcelImportWarningDto(
    int RowNumber,
    ImportWarningSeverity Severity,
    string Message);

public sealed record ExcelImportUnitPreviewDto(
    string ShortName,
    string Name,
    string? BaseUnitShortName,
    decimal FactorToBase,
    int DecimalPlaces,
    bool IsNew);

public sealed record ExcelImportCategoryPreviewDto(
    string Name,
    string ColorHex,
    int MaterialCount);

public sealed record ExcelImportPreviewDto(
    string FilePath,
    string FileName,
    string WorksheetName,
    int TotalDataRowsScanned,
    int SkippedRowsCount,
    int CategoriesCount,
    int MaterialsCount,
    int NewUnitsCount,
    int MatchedUnitsCount,
    int AutoFixesCount,
    int WarningsCount,
    bool ExcelHasDistinctCategoryColors,
    bool CanReplaceStock,
    string? ReplaceBlockedReason,
    IReadOnlyList<ExcelImportCategoryPreviewDto> Categories,
    IReadOnlyList<ExcelImportUnitPreviewDto> Units,
    IReadOnlyList<ExcelImportWarningDto> Warnings);

public sealed record ExcelImportResultDto(
    int CategoriesImported,
    int MaterialsImported,
    int UnitsCreated,
    int WarningsCount,
    string SafetyBackupPath);

public interface IExcelImportService
{
    Task<Result<ExcelImportPreviewDto>> PreviewExcelImportAsync(
        string filePath,
        ExcelImportOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<Result<ExcelImportResultDto>> ExecuteExcelImportAsync(
        string filePath,
        ExcelImportOptions options,
        CancellationToken cancellationToken = default);
}

