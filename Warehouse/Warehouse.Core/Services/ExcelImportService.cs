using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Data;
using Warehouse.Core.Domain.Entities;
using Warehouse.Core.Domain.Enums;

namespace Warehouse.Core.Services;

public sealed partial class ExcelImportService(
    IDbContextFactory<WarehouseDbContext> dbContextFactory,
    IBackupService backupService,
    ISettingsService settingsService,
    IStockUndoRedoService undoRedoService,
    TimeProvider timeProvider) : IExcelImportService
{
    private static readonly string[] CuratedPalette =
    [
        "#3B82F6", "#10B981", "#F59E0B", "#EF4444",
        "#8B5CF6", "#06B6D4", "#EC4899", "#64748B",
        "#0D9488", "#F97316", "#6366F1", "#84CC16"
    ];

    private sealed record UnitSpec(
        string ShortName,
        string Name,
        string? BaseUnitShortName,
        decimal FactorToBase,
        int DecimalPlaces);

    private static readonly Dictionary<string, UnitSpec> CanonicalUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["шт."] = new("шт.", "Штука", null, 1m, 0),
        ["шт. (дроб.)"] = new("шт. (дроб.)", "Штука (дробова)", "шт.", 1m, 2),
        ["компл."] = new("компл.", "Комплект", null, 1m, 0),
        ["пар"] = new("пар", "Пара", null, 1m, 0),
        ["уп."] = new("уп.", "Упаковка", null, 1m, 0),
        ["м"] = new("м", "Метр", null, 1m, 2),
        ["см"] = new("см", "Сантиметр", "м", 0.01m, 1),
        ["мм"] = new("мм", "Міліметр", "м", 0.001m, 1),
        ["п.м."] = new("п.м.", "Погонний метр", "м", 1m, 2),
        ["кг"] = new("кг", "Кілограм", null, 1m, 3),
        ["г"] = new("г", "Грам", "кг", 0.001m, 0),
        ["л"] = new("л", "Літр", null, 1m, 2),
        ["мл"] = new("мл", "Мілілітр", "л", 0.001m, 0),
        ["м²"] = new("м²", "Квадратний метр", null, 1m, 2)
    };

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\s+V\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex TrailingVWithSpaceRegex();

    [GeneratedRegex(@"V\s*$", RegexOptions.Compiled)]
    private static partial Regex TrailingCapitalVRegex();

    private sealed class ParsedCategory
    {
        public required string Name { get; init; }
        public string? ExtractedHex { get; set; }
        public string ResolvedHex { get; set; } = "#3B82F6";
        public int SortOrder { get; set; }
    }

    private sealed class ParsedMaterial
    {
        public int SourceRow { get; init; }
        public required string CategoryName { get; init; }
        public required string Name { get; set; }
        public required string UnitShortName { get; set; }
        public decimal Quantity { get; set; }
    }

    private sealed class ParsedWorkbookResult
    {
        public required string FilePath { get; init; }
        public required string FileName { get; init; }
        public required string WorksheetName { get; init; }
        public int TotalDataRowsScanned { get; init; }
        public int SkippedRowsCount { get; init; }
        public int AutoFixesCount { get; init; }
        public bool ExcelHasDistinctCategoryColors { get; init; }
        public bool CanReplaceStock { get; init; }
        public string? ReplaceBlockedReason { get; init; }
        public required List<ParsedCategory> Categories { get; init; }
        public required List<ParsedMaterial> Materials { get; init; }
        public required Dictionary<string, UnitSpec> RequiredUnits { get; init; }
        public required List<ExcelImportWarningDto> Warnings { get; init; }
        public required Dictionary<string, MeasurementUnit> ExistingUnitsByShortName { get; init; }
    }

    public async Task<Result<ExcelImportPreviewDto>> PreviewExcelImportAsync(
        string filePath,
        ExcelImportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveOptions = options ?? new ExcelImportOptions();
        var parsedResult = await ParseAndAnalyzeAsync(filePath, effectiveOptions, cancellationToken);
        if (parsedResult.IsFailure)
        {
            return Result<ExcelImportPreviewDto>.Fail(parsedResult.Error!);
        }

        var data = parsedResult.Value;
        var countByCategory = data.Materials
            .GroupBy(m => m.CategoryName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var categoryPreviews = data.Categories
            .Select(c => new ExcelImportCategoryPreviewDto(
                c.Name,
                c.ResolvedHex,
                countByCategory.GetValueOrDefault(c.Name)))
            .ToList();

        var unitPreviews = new List<ExcelImportUnitPreviewDto>();
        var newUnits = 0;
        var matchedUnits = 0;

        foreach (var spec in data.RequiredUnits.Values.OrderBy(u => u.BaseUnitShortName is null ? 0 : 1).ThenBy(u => u.ShortName, StringComparer.OrdinalIgnoreCase))
        {
            var isNew = !data.ExistingUnitsByShortName.ContainsKey(spec.ShortName);
            if (isNew)
            {
                newUnits++;
            }
            else
            {
                matchedUnits++;
            }

            unitPreviews.Add(new ExcelImportUnitPreviewDto(
                spec.ShortName,
                spec.Name,
                spec.BaseUnitShortName,
                spec.FactorToBase,
                spec.DecimalPlaces,
                isNew));
        }

        var preview = new ExcelImportPreviewDto(
            FilePath: data.FilePath,
            FileName: data.FileName,
            WorksheetName: data.WorksheetName,
            TotalDataRowsScanned: data.TotalDataRowsScanned,
            SkippedRowsCount: data.SkippedRowsCount,
            CategoriesCount: categoryPreviews.Count,
            MaterialsCount: data.Materials.Count,
            NewUnitsCount: newUnits,
            MatchedUnitsCount: matchedUnits,
            AutoFixesCount: data.AutoFixesCount,
            WarningsCount: data.Warnings.Count,
            ExcelHasDistinctCategoryColors: data.ExcelHasDistinctCategoryColors,
            CanReplaceStock: data.CanReplaceStock,
            ReplaceBlockedReason: data.ReplaceBlockedReason,
            Categories: categoryPreviews,
            Units: unitPreviews,
            Warnings: data.Warnings);

        return Result<ExcelImportPreviewDto>.Ok(preview);
    }

    public async Task<Result<ExcelImportResultDto>> ExecuteExcelImportAsync(
        string filePath,
        ExcelImportOptions options,
        CancellationToken cancellationToken = default)
    {
        var parsedResult = await ParseAndAnalyzeAsync(filePath, options, cancellationToken);
        if (parsedResult.IsFailure)
        {
            return Result<ExcelImportResultDto>.Fail(parsedResult.Error!);
        }

        var data = parsedResult.Value;

        if (data.Materials.Count == 0 && data.Categories.Count == 0)
        {
            return Result<ExcelImportResultDto>.Fail(Error.Validation(
                "У вибраному файлі Excel не знайдено жодної категорії або матеріалу для імпорту."));
        }

        if (options.Mode == ExcelImportMode.ReplaceStock && !data.CanReplaceStock)
        {
            return Result<ExcelImportResultDto>.Fail(Error.InUse(
                data.ReplaceBlockedReason
                ?? "Неможливо замінити склад: існуючі матеріали використовуються у ремонтних відомостях."));
        }

        var backupDir = settingsService.Current.BackupDirectory;
        var safetyBackup = await backupService.CreateManagedBackupAsync(
            backupDir,
            filePrefix: "pre_import",
            maxBackupsToKeep: null,
            cancellationToken);

        if (safetyBackup.IsFailure)
        {
            return Result<ExcelImportResultDto>.Fail(Error.Unexpected(
                $"Імпорт скасовано: не вдалося створити захисну резервну копію ({safetyBackup.Error!.Message})."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Вимикаємо автодетекцію змін EF Core, щоб прискорити пакетну вставку.
        var previousAutoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        try
        {
            if (options.Mode == ExcelImportMode.ReplaceStock)
            {
                if (await db.RepairOrderItems.AnyAsync(cancellationToken))
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Result<ExcelImportResultDto>.Fail(Error.InUse(
                        "Неможливо замінити склад: у базі є ремонтні відомості, що посилаються на поточні матеріали."));
                }

                await db.Database.ExecuteSqlRawAsync("DELETE FROM StockTransactions;", cancellationToken);
                await db.Database.ExecuteSqlRawAsync("DELETE FROM Materials;", cancellationToken);
                await db.Database.ExecuteSqlRawAsync("DELETE FROM Categories;", cancellationToken);
            }

            var dbUnits = await db.MeasurementUnits.ToListAsync(cancellationToken);
            var unitsByShortName = dbUnits.ToDictionary(u => u.ShortName, StringComparer.OrdinalIgnoreCase);
            var unitsByName = dbUnits.ToDictionary(u => u.Name, StringComparer.OrdinalIgnoreCase);
            var unitsCreated = 0;

            // Підвищуємо точність «мм» до 1 знака після коми, бо в Excel трапляються десяті частки.
            if (data.RequiredUnits.ContainsKey("мм")
                && unitsByShortName.TryGetValue("мм", out var existingMm)
                && existingMm.DecimalPlaces < 1)
            {
                existingMm.DecimalPlaces = 1;
                db.MeasurementUnits.Update(existingMm);
                await db.SaveChangesAsync(cancellationToken);
            }

            var addedBaseUnits = new List<MeasurementUnit>();
            foreach (var spec in data.RequiredUnits.Values.Where(s => s.BaseUnitShortName is null))
            {
                if (unitsByShortName.ContainsKey(spec.ShortName))
                {
                    continue;
                }

                var uniqueName = EnsureUniqueUnitName(spec.Name, unitsByName);
                var unit = new MeasurementUnit
                {
                    Name = uniqueName,
                    ShortName = spec.ShortName,
                    DecimalPlaces = spec.DecimalPlaces,
                    BaseUnitId = null,
                    FactorToBase = 1m
                };

                db.MeasurementUnits.Add(unit);
                addedBaseUnits.Add(unit);
                unitsByShortName[unit.ShortName] = unit;
                unitsByName[unit.Name] = unit;
                unitsCreated++;
            }

            if (addedBaseUnits.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            var addedDerivedUnits = new List<MeasurementUnit>();
            foreach (var spec in data.RequiredUnits.Values.Where(s => s.BaseUnitShortName is not null))
            {
                if (unitsByShortName.ContainsKey(spec.ShortName))
                {
                    continue;
                }

                int? baseUnitId = unitsByShortName.TryGetValue(spec.BaseUnitShortName!, out var baseUnit)
                    ? baseUnit.Id
                    : null;

                var uniqueName = EnsureUniqueUnitName(spec.Name, unitsByName);
                var unit = new MeasurementUnit
                {
                    Name = uniqueName,
                    ShortName = spec.ShortName,
                    DecimalPlaces = spec.DecimalPlaces,
                    BaseUnitId = baseUnitId,
                    FactorToBase = baseUnitId.HasValue ? spec.FactorToBase : 1m
                };

                db.MeasurementUnits.Add(unit);
                addedDerivedUnits.Add(unit);
                unitsByShortName[unit.ShortName] = unit;
                unitsByName[unit.Name] = unit;
                unitsCreated++;
            }

            if (addedDerivedUnits.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            var existingCategories = await db.Categories.ToListAsync(cancellationToken);
            var categoriesByName = existingCategories.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            var nextSortOrder = existingCategories.Count == 0 ? 0 : existingCategories.Max(c => c.SortOrder) + 1;
            var categoriesCreated = 0;

            foreach (var cat in data.Categories)
            {
                if (categoriesByName.ContainsKey(cat.Name))
                {
                    continue;
                }

                var entity = new Category
                {
                    Name = cat.Name,
                    ColorHex = cat.ResolvedHex,
                    SortOrder = options.Mode == ExcelImportMode.ReplaceStock ? cat.SortOrder : nextSortOrder++
                };

                db.Categories.Add(entity);
                categoriesByName[entity.Name] = entity;
                categoriesCreated++;
            }

            if (categoriesCreated > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            var now = timeProvider.GetLocalNow().DateTime;
            var importComment = $"Імпорт з Excel ({data.FileName})";
            const int batchSize = 500;

            var importedMaterialsCount = 0;
            for (var offset = 0; offset < data.Materials.Count; offset += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var chunk = data.Materials.Skip(offset).Take(batchSize).ToList();
                var materialEntities = new List<Material>(chunk.Count);

                foreach (var item in chunk)
                {
                    var cat = categoriesByName[item.CategoryName];
                    var unit = unitsByShortName[item.UnitShortName];
                    var roundedQty = unit.Round(Math.Max(0m, item.Quantity));

                    var entity = new Material
                    {
                        Name = item.Name,
                        Quantity = roundedQty,
                        CategoryId = cat.Id,
                        UnitId = unit.Id
                    };

                    materialEntities.Add(entity);
                    db.Materials.Add(entity);
                }

                await db.SaveChangesAsync(cancellationToken);

                foreach (var entity in materialEntities)
                {
                    var unit = dbUnits.FirstOrDefault(u => u.Id == entity.UnitId)
                        ?? unitsByShortName.Values.First(u => u.Id == entity.UnitId);

                    db.StockTransactions.Add(new StockTransaction
                    {
                        MaterialId = entity.Id,
                        DeltaQuantity = entity.Quantity,
                        BalanceAfter = entity.Quantity,
                        UnitShortName = unit.ShortName,
                        OperationType = StockOperationType.InitialBalance,
                        Comment = importComment,
                        CreatedAt = now
                    });
                }

                await db.SaveChangesAsync(cancellationToken);
                importedMaterialsCount += materialEntities.Count;
            }

            await transaction.CommitAsync(cancellationToken);
            undoRedoService.Clear();

            return Result<ExcelImportResultDto>.Ok(new ExcelImportResultDto(
                CategoriesImported: options.Mode == ExcelImportMode.ReplaceStock ? data.Categories.Count : categoriesCreated,
                MaterialsImported: importedMaterialsCount,
                UnitsCreated: unitsCreated,
                WarningsCount: data.Warnings.Count,
                SafetyBackupPath: safetyBackup.Value.FilePath));
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<ExcelImportResultDto>.Fail(Error.Unexpected(
                $"Помилка запису імпортованих даних у базу: {ex.Message}"));
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = previousAutoDetect;
        }
    }

    private async Task<Result<ParsedWorkbookResult>> ParseAndAnalyzeAsync(
        string filePath,
        ExcelImportOptions options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Result<ParsedWorkbookResult>.Fail(Error.NotFound("Файл Excel не знайдено."));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var existingUnits = await db.MeasurementUnits.AsNoTracking().ToListAsync(cancellationToken);
        var existingUnitsByShortName = existingUnits.ToDictionary(u => u.ShortName, StringComparer.OrdinalIgnoreCase);

        var hasOrderReferences = await db.RepairOrderItems.AsNoTracking().AnyAsync(cancellationToken);
        var canReplaceStock = !hasOrderReferences;
        var replaceBlockedReason = hasOrderReferences
            ? "Повна заміна недоступна: у базі є ремонтні відомості, які посилаються на поточні матеріали. Оберіть «Додати до існуючого»."
            : null;

        var existingMaterialNames = options.Mode == ExcelImportMode.AppendToExisting
            ? (await db.Materials.AsNoTracking().Select(m => m.Name).ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return await Task.Run(() => ParseWorkbookCore(
            filePath,
            options,
            existingUnitsByShortName,
            existingMaterialNames,
            canReplaceStock,
            replaceBlockedReason,
            cancellationToken), cancellationToken);
    }

    private static Result<ParsedWorkbookResult> ParseWorkbookCore(
        string filePath,
        ExcelImportOptions options,
        Dictionary<string, MeasurementUnit> existingUnitsByShortName,
        HashSet<string> existingMaterialNames,
        bool canReplaceStock,
        string? replaceBlockedReason,
        CancellationToken cancellationToken)
    {
        XLWorkbook workbook;
        using var sanitizedStream = new MemoryStream();
        try
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                SanitizeExcelZipStream(fs, sanitizedStream);
            }

            sanitizedStream.Position = 0;
            workbook = new XLWorkbook(sanitizedStream);
        }
        catch (Exception ex)
        {
            return Result<ParsedWorkbookResult>.Fail(Error.Validation(
                $"Не вдалося відкрити файл Excel: {ex.Message}"));
        }

        using (workbook)
        {
            var (worksheet, headerInfo) = FindTargetWorksheet(workbook);
            if (worksheet is null || headerInfo is null)
            {
                return Result<ParsedWorkbookResult>.Fail(Error.Validation(
                    "У книзі Excel не знайдено аркуш «Склад» або таблицю з колонками «Наименование», «Ед», «Остатки»."));
            }

            var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerInfo.HeaderRow;
            var startRow = headerInfo.HeaderRow + 1;

            // Попередній прохід: перевіряємо, чи нумерує файл категорії в колонці A.
            var sheetUsesCategoryNumbers = false;
            if (headerInfo.IndexCol > 0)
            {
                for (var r = startRow; r <= lastRow; r++)
                {
                    var idxCell = worksheet.Cell(r, headerInfo.IndexCol);
                    var nameCell = worksheet.Cell(r, headerInfo.NameCol);
                    var unitCell = worksheet.Cell(r, headerInfo.UnitCol);
                    var qtyCell = worksheet.Cell(r, headerInfo.QtyCol);

                    if (TryGetPositiveInteger(idxCell, out _)
                        && !IsCellEmpty(nameCell)
                        && nameCell.Style.Font.Bold
                        && IsCellEmpty(unitCell)
                        && IsCellEmpty(qtyCell))
                    {
                        sheetUsesCategoryNumbers = true;
                        break;
                    }
                }
            }

            var categories = new List<ParsedCategory>();
            var categoriesByName = new Dictionary<string, ParsedCategory>(StringComparer.OrdinalIgnoreCase);
            var rawMaterials = new List<ParsedMaterial>();
            var requiredUnits = new Dictionary<string, UnitSpec>(StringComparer.OrdinalIgnoreCase);
            var warnings = new List<ExcelImportWarningDto>();

            ParsedCategory? currentCategory = null;
            var totalDataRowsScanned = 0;
            var skippedRows = 0;
            var autoFixes = 0;

            for (var r = startRow; r <= lastRow; r++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                totalDataRowsScanned++;

                var idxCell = headerInfo.IndexCol > 0 ? worksheet.Cell(r, headerInfo.IndexCol) : null;
                var nameCell = worksheet.Cell(r, headerInfo.NameCol);
                var unitCell = worksheet.Cell(r, headerInfo.UnitCol);
                var qtyCell = worksheet.Cell(r, headerInfo.QtyCol);

                var rawName = GetCellText(nameCell);
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    skippedRows++;
                    continue;
                }

                var unitEmpty = IsCellEmpty(unitCell);
                var qtyEmpty = IsCellEmpty(qtyCell);
                var hasIndexNumber = idxCell is not null && TryGetPositiveInteger(idxCell, out _);
                var isBold = nameCell.Style.Font.Bold;
                var extractedFill = TryExtractFillHex(nameCell, workbook);

                var isCategory = sheetUsesCategoryNumbers
                    ? hasIndexNumber && isBold && unitEmpty && qtyEmpty
                    : (isBold || extractedFill is not null) && unitEmpty && qtyEmpty;

                if (isCategory)
                {
                    var cleanedCatName = CleanCategoryName(rawName);
                    if (string.IsNullOrWhiteSpace(cleanedCatName))
                    {
                        skippedRows++;
                        continue;
                    }

                    if (!categoriesByName.TryGetValue(cleanedCatName, out var existingCat))
                    {
                        existingCat = new ParsedCategory
                        {
                            Name = cleanedCatName,
                            ExtractedHex = extractedFill,
                            SortOrder = categories.Count
                        };
                        categories.Add(existingCat);
                        categoriesByName[cleanedCatName] = existingCat;
                    }
                    else if (existingCat.ExtractedHex is null && extractedFill is not null)
                    {
                        existingCat.ExtractedHex = extractedFill;
                    }

                    currentCategory = existingCat;
                    continue;
                }

                // Пропускаємо інформаційні підзаголовки без номера, одиниці та залишку.
                if (unitEmpty && qtyEmpty && !hasIndexNumber)
                {
                    skippedRows++;
                    continue;
                }

                // Якщо матеріал іде до першої категорії, відносимо його до «Без категорії».
                if (currentCategory is null)
                {
                    const string fallbackCat = "Без категорії";
                    currentCategory = new ParsedCategory
                    {
                        Name = fallbackCat,
                        SortOrder = categories.Count
                    };
                    categories.Add(currentCategory);
                    categoriesByName[fallbackCat] = currentCategory;
                    warnings.Add(new ExcelImportWarningDto(
                        r,
                        ImportWarningSeverity.Warning,
                        $"Матеріал «{CleanMaterialName(rawName)}» знайдено до першої категорії — віднесено до «{fallbackCat}»."));
                }

                var materialName = CleanMaterialName(rawName);

                var qty = ParseQuantity(qtyCell, r, materialName, warnings, ref autoFixes);
                var unitSpec = NormalizeUnit(unitCell, qty, r, materialName, warnings, ref autoFixes);
                RegisterUnitWithDependencies(unitSpec, requiredUnits);

                var roundedQty = Math.Round(qty, unitSpec.DecimalPlaces, MidpointRounding.AwayFromZero);

                rawMaterials.Add(new ParsedMaterial
                {
                    SourceRow = r,
                    CategoryName = currentCategory.Name,
                    Name = materialName,
                    UnitShortName = unitSpec.ShortName,
                    Quantity = roundedQty
                });
            }

            var distinctExcelColors = categories
                .Where(c => !string.IsNullOrWhiteSpace(c.ExtractedHex))
                .Select(c => c.ExtractedHex!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var excelHasDistinctColors = distinctExcelColors.Count >= 2;
            var usePalette = options.UseAppColorPalette || !excelHasDistinctColors;

            for (var i = 0; i < categories.Count; i++)
            {
                var cat = categories[i];
                cat.ResolvedHex = !usePalette && !string.IsNullOrWhiteSpace(cat.ExtractedHex)
                    ? cat.ExtractedHex!
                    : CuratedPalette[i % CuratedPalette.Length];
            }

            var finalMaterials = ResolveDuplicates(
                rawMaterials,
                options.MergeDuplicatesInCategory,
                existingMaterialNames,
                requiredUnits,
                warnings,
                ref autoFixes);

            return Result<ParsedWorkbookResult>.Ok(new ParsedWorkbookResult
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                WorksheetName = worksheet.Name,
                TotalDataRowsScanned = totalDataRowsScanned,
                SkippedRowsCount = skippedRows,
                AutoFixesCount = autoFixes,
                ExcelHasDistinctCategoryColors = excelHasDistinctColors,
                CanReplaceStock = canReplaceStock,
                ReplaceBlockedReason = replaceBlockedReason,
                Categories = categories,
                Materials = finalMaterials,
                RequiredUnits = requiredUnits,
                Warnings = warnings,
                ExistingUnitsByShortName = existingUnitsByShortName
            });
        }
    }

    private static void SanitizeExcelZipStream(Stream inputStream, Stream outputStream)
    {
        using var sourceArchive = new ZipArchive(inputStream, ZipArchiveMode.Read, leaveOpen: true);
        using var targetArchive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true);

        var copiedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in sourceArchive.Entries)
        {
            var entryPath = entry.FullName.Replace('\\', '/');
            if (!ShouldSkipZipEntry(entryPath))
            {
                copiedPaths.Add(entryPath.TrimStart('/').ToLowerInvariant());
            }
        }

        foreach (var entry in sourceArchive.Entries)
        {
            var entryPath = entry.FullName.Replace('\\', '/');

            if (ShouldSkipZipEntry(entryPath))
            {
                continue;
            }

            var targetEntry = targetArchive.CreateEntry(entry.FullName, CompressionLevel.Fastest);

            using var srcStream = entry.Open();
            using var dstStream = targetEntry.Open();

            if (string.Equals(entryPath, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
            {
                var xml = ReadUtf8String(srcStream);
                xml = FilterContentTypes(xml, copiedPaths);
                WriteUtf8String(dstStream, xml);
            }
            else if (entryPath.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                var xml = ReadUtf8String(srcStream);
                xml = FilterRelationships(xml, entryPath, copiedPaths);
                WriteUtf8String(dstStream, xml);
            }
            else if (string.Equals(entryPath, "xl/workbook.xml", StringComparison.OrdinalIgnoreCase))
            {
                var xml = ReadUtf8String(srcStream);
                xml = StripWorkbookTags(xml);
                WriteUtf8String(dstStream, xml);
            }
            else if (IsWorksheetXml(entryPath))
            {
                var xml = ReadUtf8String(srcStream);
                xml = StripWorksheetTags(xml);
                WriteUtf8String(dstStream, xml);
            }
            else
            {
                srcStream.CopyTo(dstStream);
            }
        }
    }

    private static bool ShouldSkipZipEntry(string entryPath) =>
        entryPath.StartsWith("xl/drawings/", StringComparison.OrdinalIgnoreCase)
        || entryPath.StartsWith("xl/activeX/", StringComparison.OrdinalIgnoreCase)
        || entryPath.StartsWith("xl/media/", StringComparison.OrdinalIgnoreCase)
        || string.Equals(entryPath, "xl/calcChain.xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsWorksheetXml(string entryPath) =>
        entryPath.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)
        && entryPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        && !entryPath.Contains("/_rels/", StringComparison.OrdinalIgnoreCase);

    private static string StripWorkbookTags(string xml)
    {
        xml = StripAlternateContent(xml);
        xml = StripXmlElement(xml, "definedNames");
        xml = StripXmlElement(xml, "calcPr");
        return xml;
    }

    private static string StripWorksheetTags(string xml)
    {
        xml = StripAlternateContent(xml);
        xml = StripXmlElement(xml, "drawing");
        xml = StripXmlElement(xml, "legacyDrawing");
        xml = StripXmlElement(xml, "legacyDrawingHF");
        xml = StripXmlElement(xml, "controls");
        xml = StripXmlElement(xml, "oleObjects");
        xml = StripXmlElement(xml, "tableParts");
        return xml;
    }

    private static string StripAlternateContent(string xml) =>
        Regex.Replace(
            xml,
            @"<mc:AlternateContent\b[^>]*>.*?</mc:AlternateContent>",
            match => match.Value.Contains("<control", StringComparison.OrdinalIgnoreCase)
                || match.Value.Contains("<x15ac:absPath", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : match.Value,
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static string StripXmlElement(string xml, string tagName)
    {
        var escaped = Regex.Escape(tagName);
        var pattern = $@"<(?:[a-zA-Z0-9_]+:)?{escaped}\b(?:[^>]*/>|[^>]*>.*?</(?:[a-zA-Z0-9_]+:)?{escaped}>)";
        return Regex.Replace(xml, pattern, string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
    }

    private static string FilterContentTypes(string xml, HashSet<string> copiedPaths)
    {
        var doc = XDocument.Parse(xml, System.Xml.Linq.LoadOptions.PreserveWhitespace);
        if (doc.Root is null)
        {
            return xml;
        }

        var toRemove = doc.Root
            .Elements()
            .Where(el => el.Name.LocalName == "Override")
            .Where(el =>
            {
                var partName = el.Attribute("PartName")?.Value;
                if (string.IsNullOrWhiteSpace(partName))
                {
                    return false;
                }

                var normalized = partName.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
                return !copiedPaths.Contains(normalized);
            })
            .ToList();

        foreach (var el in toRemove)
        {
            el.Remove();
        }

        return SaveXDocumentUtf8(doc);
    }

    private static string FilterRelationships(string xml, string relsEntryPath, HashSet<string> copiedPaths)
    {
        var doc = XDocument.Parse(xml, System.Xml.Linq.LoadOptions.PreserveWhitespace);
        if (doc.Root is null)
        {
            return xml;
        }

        var toRemove = doc.Root
            .Elements()
            .Where(el => el.Name.LocalName == "Relationship")
            .Where(el =>
            {
                var targetMode = el.Attribute("TargetMode")?.Value;
                if (string.Equals(targetMode, "External", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var target = el.Attribute("Target")?.Value;
                if (string.IsNullOrWhiteSpace(target))
                {
                    return false;
                }

                var resolved = ResolveRelationshipTarget(relsEntryPath, target);
                return !copiedPaths.Contains(resolved);
            })
            .ToList();

        foreach (var el in toRemove)
        {
            el.Remove();
        }

        return SaveXDocumentUtf8(doc);
    }

    private static string ResolveRelationshipTarget(string relsEntryPath, string target)
    {
        var normalizedTarget = target.Replace('\\', '/');
        if (normalizedTarget.StartsWith('/'))
        {
            return normalizedTarget.TrimStart('/').ToLowerInvariant();
        }

        var normalizedRels = relsEntryPath.Replace('\\', '/');
        var baseDir = string.Empty;
        var relsIdx = normalizedRels.IndexOf("/_rels/", StringComparison.OrdinalIgnoreCase);
        if (relsIdx >= 0)
        {
            baseDir = normalizedRels[..relsIdx];
        }

        var stack = new List<string>();
        if (!string.IsNullOrEmpty(baseDir))
        {
            stack.AddRange(baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries));
        }

        foreach (var segment in normalizedTarget.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(segment);
        }

        return string.Join('/', stack).ToLowerInvariant();
    }

    private static string SaveXDocumentUtf8(XDocument doc)
    {
        using var ms = new MemoryStream();
        using (var xmlWriter = System.Xml.XmlWriter.Create(ms, new System.Xml.XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false
        }))
        {
            doc.Save(xmlWriter);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string ReadUtf8String(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private static void WriteUtf8String(Stream stream, string content)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        writer.Write(content);
    }

    private sealed record HeaderInfo(int HeaderRow, int IndexCol, int NameCol, int UnitCol, int QtyCol);

    private static (IXLWorksheet? Sheet, HeaderInfo? Header) FindTargetWorksheet(XLWorkbook workbook)
    {
        // Спочатку шукаємо аркуш «Склад» з урахуванням латинської C замість кириличної С.
        foreach (var ws in workbook.Worksheets)
        {
            if (NormalizeSheetName(ws.Name) == "склад")
            {
                var header = DetectHeaderRow(ws);
                if (header is not null)
                {
                    return (ws, header);
                }
            }
        }

        // Запасний варіант: будь-який аркуш із потрібними заголовками колонок.
        foreach (var ws in workbook.Worksheets)
        {
            var header = DetectHeaderRow(ws);
            if (header is not null)
            {
                return (ws, header);
            }
        }

        return (null, null);
    }

    private static string NormalizeSheetName(string name)
    {
        var chars = name.Trim().ToLowerInvariant().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                'c' => 'с',
                'k' => 'к',
                'a' => 'а',
                'o' => 'о',
                'e' => 'е',
                'p' => 'р',
                'x' => 'х',
                _ => chars[i]
            };
        }

        return new string(chars);
    }

    private static HeaderInfo? DetectHeaderRow(IXLWorksheet ws)
    {
        var maxScanRow = Math.Min(25, ws.LastRowUsed()?.RowNumber() ?? 0);
        if (maxScanRow <= 0)
        {
            return null;
        }

        var maxScanCol = Math.Min(20, ws.LastColumnUsed()?.ColumnNumber() ?? 10);

        for (var r = 1; r <= maxScanRow; r++)
        {
            var nameCol = -1;
            var unitCol = -1;
            var qtyCol = -1;

            for (var c = 1; c <= maxScanCol; c++)
            {
                var text = GetCellText(ws.Cell(r, c)).Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (nameCol < 0 && (text.Contains("наименован") || text.Contains("найменуван") || text == "назва" || text.Contains("назва товар")))
                {
                    nameCol = c;
                }
                else if (unitCol < 0 && (text == "ед" || text.StartsWith("ед.") || text.StartsWith("ед ") || text == "од" || text.StartsWith("од.") || text.StartsWith("од ")))
                {
                    unitCol = c;
                }
                else if (text.Contains("остат") || text.Contains("залиш"))
                {
                    qtyCol = c;
                }
            }

            if (nameCol > 0 && unitCol > 0 && qtyCol > 0)
            {
                var indexCol = nameCol > 1 ? 1 : -1;
                return new HeaderInfo(r, indexCol, nameCol, unitCol, qtyCol);
            }
        }

        return null;
    }

    private static decimal ParseQuantity(
        IXLCell qtyCell,
        int rowNumber,
        string materialName,
        List<ExcelImportWarningDto> warnings,
        ref int autoFixes)
    {
        if (IsCellEmpty(qtyCell))
        {
            autoFixes++;
            warnings.Add(new ExcelImportWarningDto(
                rowNumber,
                ImportWarningSeverity.Warning,
                $"Порожній залишок для «{materialName}» — встановлено 0."));
            return 0m;
        }

        decimal parsed;
        if (qtyCell.DataType == XLDataType.Number)
        {
            parsed = Math.Round((decimal)qtyCell.GetDouble(), 4, MidpointRounding.AwayFromZero);
        }
        else if (qtyCell.TryGetValue<double>(out var numericVal))
        {
            parsed = Math.Round((decimal)numericVal, 4, MidpointRounding.AwayFromZero);
        }
        else
        {
            var raw = GetCellText(qtyCell).Trim().Replace(" ", string.Empty).Replace(',', '.');
            if (!decimal.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed))
            {
                autoFixes++;
                warnings.Add(new ExcelImportWarningDto(
                    rowNumber,
                    ImportWarningSeverity.Warning,
                    $"Некоректний залишок «{GetCellText(qtyCell).Trim()}» для «{materialName}» — встановлено 0."));
                return 0m;
            }

            parsed = Math.Round(parsed, 4, MidpointRounding.AwayFromZero);
        }

        if (parsed < 0m)
        {
            autoFixes++;
            warnings.Add(new ExcelImportWarningDto(
                rowNumber,
                ImportWarningSeverity.Warning,
                $"Від'ємний залишок ({parsed.ToString("0.####", CultureInfo.GetCultureInfo("uk-UA"))}) для «{materialName}» — замінено на 0."));
            return 0m;
        }

        return parsed;
    }

    private static UnitSpec NormalizeUnit(
        IXLCell unitCell,
        decimal quantity,
        int rowNumber,
        string materialName,
        List<ExcelImportWarningDto> warnings,
        ref int autoFixes)
    {
        var rawOriginal = GetCellText(unitCell).Trim();
        var normalizedKey = MultiSpaceRegex().Replace(rawOriginal, " ").ToLowerInvariant();

        UnitSpec spec;
        if (string.IsNullOrWhiteSpace(normalizedKey))
        {
            autoFixes++;
            warnings.Add(new ExcelImportWarningDto(
                rowNumber,
                ImportWarningSeverity.Warning,
                $"Порожня одиниця вимірювання для «{materialName}» — призначено «шт.»."));
            spec = CanonicalUnits["шт."];
        }
        else
        {
            spec = normalizedKey switch
            {
                "шт" or "шт." or "штук" or "штука" => CanonicalUnits["шт."],
                "ш" or "шг" => HandleTypoToPcs(rawOriginal, rowNumber, materialName, warnings, ref autoFixes),
                "компл" or "компл." or "кмпл" or "кмпл." or "комплект" => CanonicalUnits["компл."],
                "пар" or "пар." or "пара" => CanonicalUnits["пар"],
                "уп" or "уп." or "упаковка" => CanonicalUnits["уп."],
                "м" or "м." => CanonicalUnits["м"],
                "см" or "см." => CanonicalUnits["см"],
                "мм" or "мм." => CanonicalUnits["мм"],
                "п.м." or "п.м" or "м.п." or "м.п" or "пм" or "мп" => CanonicalUnits["п.м."],
                "кг" or "кг." => CanonicalUnits["кг"],
                "г" or "г." or "гр" or "гр." => CanonicalUnits["г"],
                "л" or "л." => CanonicalUnits["л"],
                "мл" or "мл." => CanonicalUnits["мл"],
                "м²" or "м2" or "кв.м" or "кв.м." => CanonicalUnits["м²"],
                _ => HandleUnknownUnit(rawOriginal, quantity, rowNumber, materialName, warnings, ref autoFixes)
            };
        }

        // Дробові залишки в «шт.» переводимо в сумісну одиницю «шт. (дроб.)» (2 знаки після коми).
        if (string.Equals(spec.ShortName, "шт.", StringComparison.OrdinalIgnoreCase)
            && quantity != Math.Truncate(quantity))
        {
            autoFixes++;
            warnings.Add(new ExcelImportWarningDto(
                rowNumber,
                ImportWarningSeverity.Warning,
                $"Дробовий залишок ({quantity.ToString("0.####", CultureInfo.GetCultureInfo("uk-UA"))}) у «шт.» для «{materialName}» — призначено «шт. (дроб.)»."));
            spec = CanonicalUnits["шт. (дроб.)"];
        }

        return spec;
    }

    private static UnitSpec HandleTypoToPcs(
        string rawOriginal,
        int rowNumber,
        string materialName,
        List<ExcelImportWarningDto> warnings,
        ref int autoFixes)
    {
        autoFixes++;
        warnings.Add(new ExcelImportWarningDto(
            rowNumber,
            ImportWarningSeverity.Info,
            $"Виправлено одиницю «{rawOriginal}» → «шт.» для «{materialName}»."));
        return CanonicalUnits["шт."];
    }

    private static UnitSpec HandleUnknownUnit(
        string rawOriginal,
        decimal quantity,
        int rowNumber,
        string materialName,
        List<ExcelImportWarningDto> warnings,
        ref int autoFixes)
    {
        // Пошкоджені або задовгі значення одиниць замінюємо на «шт.».
        var isCorrupted = rawOriginal.Length > 12
            || rawOriginal.Contains('(')
            || rawOriginal.Contains(')')
            || rawOriginal.Contains(' ');

        if (isCorrupted)
        {
            autoFixes++;
            warnings.Add(new ExcelImportWarningDto(
                rowNumber,
                ImportWarningSeverity.Warning,
                $"Некоректна одиниця «{rawOriginal}» для «{materialName}» — призначено «шт.»."));
            return CanonicalUnits["шт."];
        }

        var decimals = quantity != Math.Truncate(quantity) ? 2 : 0;
        return new UnitSpec(rawOriginal, rawOriginal, null, 1m, decimals);
    }

    private static void RegisterUnitWithDependencies(UnitSpec spec, Dictionary<string, UnitSpec> requiredUnits)
    {
        if (spec.BaseUnitShortName is not null
            && CanonicalUnits.TryGetValue(spec.BaseUnitShortName, out var baseSpec))
        {
            requiredUnits.TryAdd(baseSpec.ShortName, baseSpec);
        }

        if (!requiredUnits.TryGetValue(spec.ShortName, out var existing))
        {
            requiredUnits[spec.ShortName] = spec;
        }
        else if (spec.DecimalPlaces > existing.DecimalPlaces)
        {
            requiredUnits[spec.ShortName] = existing with { DecimalPlaces = spec.DecimalPlaces };
        }
    }

    private static List<ParsedMaterial> ResolveDuplicates(
        List<ParsedMaterial> rawMaterials,
        bool mergeDuplicatesInCategory,
        HashSet<string> existingDbNames,
        Dictionary<string, UnitSpec> requiredUnits,
        List<ExcelImportWarningDto> warnings,
        ref int autoFixes)
    {
        var working = new List<ParsedMaterial>(rawMaterials.Count);

        if (mergeDuplicatesInCategory)
        {
            var byCatAndName = new Dictionary<(string Cat, string Name), ParsedMaterial>(new CatNameComparer());
            foreach (var item in rawMaterials)
            {
                var key = (item.CategoryName, item.Name);
                if (!byCatAndName.TryGetValue(key, out var target))
                {
                    byCatAndName[key] = item;
                    working.Add(item);
                    continue;
                }

                if (TryConvertBetweenSpecs(item.Quantity, item.UnitShortName, target.UnitShortName, requiredUnits, out var convertedQty))
                {
                    // Якщо до цілочисельних «шт.» додається дробова кількість, підвищуємо одиницю до «шт. (дроб.)».
                    if (string.Equals(target.UnitShortName, "шт.", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(item.UnitShortName, "шт. (дроб.)", StringComparison.OrdinalIgnoreCase))
                    {
                        target.UnitShortName = "шт. (дроб.)";
                        RegisterUnitWithDependencies(CanonicalUnits["шт. (дроб.)"], requiredUnits);
                    }

                    var targetDecimals = requiredUnits[target.UnitShortName].DecimalPlaces;
                    target.Quantity = Math.Round(target.Quantity + convertedQty, targetDecimals, MidpointRounding.AwayFromZero);
                    autoFixes++;
                    warnings.Add(new ExcelImportWarningDto(
                        item.SourceRow,
                        ImportWarningSeverity.Info,
                        $"Дублікат «{item.Name}» у категорії «{item.CategoryName}» просумовано (+{item.Quantity.ToString("0.####", CultureInfo.GetCultureInfo("uk-UA"))} {item.UnitShortName})."));
                }
                else
                {
                    working.Add(item);
                }
            }
        }
        else
        {
            working.AddRange(rawMaterials);
        }

        // Додаємо суфікс до дублікатів, бо Material.Name має унікальний індекс у SQLite.
        var usedNames = new HashSet<string>(existingDbNames, StringComparer.OrdinalIgnoreCase);
        foreach (var item in working)
        {
            if (usedNames.Add(item.Name))
            {
                continue;
            }

            var baseName = item.Name;
            var suffixIndex = 2;
            string candidate;
            do
            {
                var suffix = $" ({suffixIndex})";
                var maxBaseLen = Math.Max(1, 200 - suffix.Length);
                var trimmedBase = baseName.Length > maxBaseLen ? baseName[..maxBaseLen].TrimEnd() : baseName;
                candidate = $"{trimmedBase}{suffix}";
                suffixIndex++;
            }
            while (!usedNames.Add(candidate));

            item.Name = candidate;
            autoFixes++;
            warnings.Add(new ExcelImportWarningDto(
                item.SourceRow,
                ImportWarningSeverity.Warning,
                $"Дублікат назви «{baseName}» у категорії «{item.CategoryName}» — збережено як «{candidate}»."));
        }

        return working;
    }

    private static bool TryConvertBetweenSpecs(
        decimal quantity,
        string sourceShortName,
        string targetShortName,
        Dictionary<string, UnitSpec> requiredUnits,
        out decimal converted)
    {
        converted = 0m;
        if (string.Equals(sourceShortName, targetShortName, StringComparison.OrdinalIgnoreCase))
        {
            converted = quantity;
            return true;
        }

        if (!requiredUnits.TryGetValue(sourceShortName, out var src)
            || !requiredUnits.TryGetValue(targetShortName, out var dst))
        {
            return false;
        }

        var srcRoot = src.BaseUnitShortName ?? src.ShortName;
        var dstRoot = dst.BaseUnitShortName ?? dst.ShortName;
        if (!string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var inRoot = quantity * src.FactorToBase;
        converted = inRoot / dst.FactorToBase;
        return true;
    }

    private static string EnsureUniqueUnitName(string desiredName, Dictionary<string, MeasurementUnit> unitsByName)
    {
        if (!unitsByName.ContainsKey(desiredName))
        {
            return desiredName;
        }

        var index = 2;
        string candidate;
        do
        {
            candidate = $"{desiredName} ({index})";
            index++;
        }
        while (unitsByName.ContainsKey(candidate));

        return candidate;
    }

    private static string CleanMaterialName(string raw)
    {
        var cleaned = MultiSpaceRegex().Replace(raw.Trim(), " ");
        return cleaned.Length > 200 ? cleaned[..200].TrimEnd() : cleaned;
    }

    private static string CleanCategoryName(string raw)
    {
        var collapsed = MultiSpaceRegex().Replace(raw.Trim(), " ");
        var stripped = TrailingVWithSpaceRegex().Replace(collapsed, string.Empty).Trim();
        if (stripped == collapsed && stripped.Length > 1 && stripped.EndsWith('V'))
        {
            stripped = TrailingCapitalVRegex().Replace(stripped, string.Empty).Trim();
        }

        return stripped.Length > 100 ? stripped[..100].TrimEnd() : stripped;
    }

    private static string GetCellText(IXLCell cell)
    {
        if (cell.IsEmpty())
        {
            return string.Empty;
        }

        try
        {
            return cell.GetFormattedString();
        }
        catch
        {
            return cell.Value.ToString();
        }
    }

    private static bool IsCellEmpty(IXLCell cell) =>
        cell.IsEmpty() || string.IsNullOrWhiteSpace(GetCellText(cell));

    private static bool TryGetPositiveInteger(IXLCell cell, out int value)
    {
        value = 0;
        if (cell.IsEmpty())
        {
            return false;
        }

        if (cell.DataType == XLDataType.Number)
        {
            var d = cell.GetDouble();
            if (d >= 1 && d <= 100_000 && Math.Abs(d - Math.Round(d)) < 1e-6)
            {
                value = (int)Math.Round(d);
                return true;
            }

            return false;
        }

        var text = GetCellText(cell).Trim().TrimEnd('.');
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 1;
    }

    private static string? TryExtractFillHex(IXLCell cell, XLWorkbook workbook)
    {
        var fill = cell.Style.Fill;
        if (fill.PatternType == XLFillPatternValues.None)
        {
            return null;
        }

        var bg = fill.BackgroundColor;
        if (bg is null)
        {
            return null;
        }

        System.Drawing.Color color;
        switch (bg.ColorType)
        {
            case XLColorType.Color:
                color = bg.Color;
                break;

            case XLColorType.Theme:
                var resolved = workbook.Theme.ResolveThemeColor(bg.ThemeColor);
                color = ApplyExcelTint(resolved.Color, bg.ThemeTint);
                break;

            case XLColorType.Indexed:
                if (bg.Indexed >= 64)
                {
                    return null;
                }

                color = bg.Color;
                break;

            default:
                return null;
        }

        if (color.A == 0 || (color.R == 255 && color.G == 255 && color.B == 255) || (color.R == 0 && color.G == 0 && color.B == 0))
        {
            return null;
        }

        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static System.Drawing.Color ApplyExcelTint(System.Drawing.Color baseColor, double tint)
    {
        if (Math.Abs(tint) < 1e-6)
        {
            return baseColor;
        }

        RgbToHsl(baseColor.R, baseColor.G, baseColor.B, out var h, out var s, out var l);
        l = tint < 0
            ? l * (1.0 + tint)
            : l * (1.0 - tint) + tint;
        l = Math.Clamp(l, 0.0, 1.0);

        HslToRgb(h, s, l, out var r, out var g, out var b);
        return System.Drawing.Color.FromArgb(255, r, g, b);
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        var r = rByte / 255.0;
        var g = gByte / 255.0;
        var b = bByte / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;

        if (Math.Abs(max - min) < 1e-9)
        {
            h = 0;
            s = 0;
            return;
        }

        var d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

        if (Math.Abs(max - r) < 1e-9)
        {
            h = ((g - b) / d + (g < b ? 6.0 : 0.0)) / 6.0;
        }
        else if (Math.Abs(max - g) < 1e-9)
        {
            h = ((b - r) / d + 2.0) / 6.0;
        }
        else
        {
            h = ((r - g) / d + 4.0) / 6.0;
        }
    }

    private static void HslToRgb(double h, double s, double l, out byte r, out byte g, out byte b)
    {
        if (Math.Abs(s) < 1e-9)
        {
            var gray = (byte)Math.Round(l * 255.0);
            r = g = b = gray;
            return;
        }

        var q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        var p = 2.0 * l - q;

        r = (byte)Math.Round(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0);
        g = (byte)Math.Round(HueToRgb(p, q, h) * 255.0);
        b = (byte)Math.Round(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0);
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1.0;
        if (t > 1) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }

    private sealed class CatNameComparer : IEqualityComparer<(string Cat, string Name)>
    {
        public bool Equals((string Cat, string Name) x, (string Cat, string Name) y) =>
            string.Equals(x.Cat, y.Cat, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Cat, string Name) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Cat),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
}

