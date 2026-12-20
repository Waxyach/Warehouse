using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Stock;

namespace Warehouse.Core.Contracts.Export;

public enum AnalyticsExportDimension
{
    Equipment = 0,
    Category = 1,
    Assignee = 2
}

public sealed record AnalyticsPdfExportOptions(
    bool IncludeMaterialsTable = true,
    bool IncludeCategorySummary = true,
    bool IncludeDimensionBreakdown = true,
    AnalyticsExportDimension ActiveDimension = AnalyticsExportDimension.Equipment,
    bool CompareWithPrevious = true,
    int? CategoryId = null);

public interface IExportService
{
    Task<Result<byte[]>> ExportStockPdfAsync(StockFilter? filter = null, CancellationToken cancellationToken = default);
    Task<Result> ExportStockPdfAsync(string filePath, StockFilter? filter = null, CancellationToken cancellationToken = default);

    Task<Result<byte[]>> ExportStockExcelAsync(StockFilter? filter = null, CancellationToken cancellationToken = default);
    Task<Result> ExportStockExcelAsync(string filePath, StockFilter? filter = null, CancellationToken cancellationToken = default);

    Task<Result<byte[]>> ExportRepairOrderPdfAsync(int repairOrderId, CancellationToken cancellationToken = default);
    Task<Result> ExportRepairOrderPdfAsync(int repairOrderId, string filePath, CancellationToken cancellationToken = default);

    Task<Result<byte[]>> ExportRepairOrderExcelAsync(int repairOrderId, CancellationToken cancellationToken = default);
    Task<Result> ExportRepairOrderExcelAsync(int repairOrderId, string filePath, CancellationToken cancellationToken = default);

    Task<Result<byte[]>> ExportAnalyticsPdfAsync(DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default);
    Task<Result> ExportAnalyticsPdfAsync(DateTime periodStart, DateTime periodEnd, string filePath, CancellationToken cancellationToken = default);
    Task<Result<byte[]>> ExportAnalyticsPdfAsync(DateTime periodStart, DateTime periodEnd, AnalyticsPdfExportOptions options, CancellationToken cancellationToken = default);
    Task<Result> ExportAnalyticsPdfAsync(DateTime periodStart, DateTime periodEnd, string filePath, AnalyticsPdfExportOptions options, CancellationToken cancellationToken = default);

    Task<Result<byte[]>> ExportAnalyticsExcelAsync(DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default);
    Task<Result> ExportAnalyticsExcelAsync(DateTime periodStart, DateTime periodEnd, string filePath, CancellationToken cancellationToken = default);
}

