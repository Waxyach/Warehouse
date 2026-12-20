using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Helpers;
using Warehouse.Services;

namespace Warehouse.ViewModels;

public sealed partial class StatisticsViewModel : ObservableObject
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    private readonly IAnalyticsService _analyticsService;
    private readonly IDictionaryService _dictionaryService;
    private readonly IExportService _exportService;
    private readonly ISettingsService _settingsService;
    private readonly IWindowService _windowService;

    private ConsumptionAnalyticsDto? _latestData;
    private CancellationTokenSource? _materialsFilterCts;
    private bool _suppressRefresh;

    [ObservableProperty]
    public partial StatisticsPreset ActivePreset { get; set; } = StatisticsPreset.Month;

    [ObservableProperty]
    public partial DateTimeOffset? PeriodStart { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset? PeriodEnd { get; set; }

    [ObservableProperty]
    public partial ComparisonModeOption? SelectedComparisonMode { get; set; }

    [ObservableProperty]
    public partial bool CompareWithPrevious { get; set; } = true;

    [ObservableProperty]
    public partial CategoryFilterOption? SelectedFilterCategory { get; set; }

    [ObservableProperty]
    public partial int CurrentOrderCount { get; set; }

    [ObservableProperty]
    public partial string PreviousOrderComparisonText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int UniqueMaterialsCount { get; set; }

    [ObservableProperty]
    public partial int EquipmentInvolvedCount { get; set; }

    [ObservableProperty]
    public partial string MaterialSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MaterialCountLabel { get; set; } = "Усі 0 позицій";

    [ObservableProperty]
    public partial bool IsTableEmpty { get; set; }

    [ObservableProperty]
    public partial StatisticsDimensionTab SelectedDimensionTab { get; set; } = StatisticsDimensionTab.Equipment;

    [ObservableProperty]
    public partial string EquipmentTabLabel { get; set; } = "За технікою (0)";

    [ObservableProperty]
    public partial string CategoryTabLabel { get; set; } = "За категоріями (0)";

    [ObservableProperty]
    public partial string AssigneeTabLabel { get; set; } = "За відповідальними (0)";

    [ObservableProperty]
    public partial string CurrentPeriodLegend { get; set; } = "Поточний період";

    [ObservableProperty]
    public partial string PreviousPeriodLegend { get; set; } = "Попередній період";

    [ObservableProperty]
    public partial bool IsDimensionsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public StatisticsViewModel(
        IAnalyticsService analyticsService,
        IDictionaryService dictionaryService,
        IExportService exportService,
        ISettingsService settingsService,
        IWindowService windowService)
    {
        _analyticsService = analyticsService;
        _dictionaryService = dictionaryService;
        _exportService = exportService;
        _settingsService = settingsService;
        _windowService = windowService;

        ComparisonModes =
        [
            new ComparisonModeOption(true, "З попереднім періодом"),
            new ComparisonModeOption(false, "Без порівняння")
        ];

        _suppressRefresh = true;
        try
        {
            var cfg = _settingsService.Current;
            CompareWithPrevious = cfg.DefaultStatisticsCompareWithPrevious;
            SelectedComparisonMode = ComparisonModes.First(m => m.CompareWithPrevious == CompareWithPrevious);

            var preset = cfg.DefaultStatisticsPeriod switch
            {
                DefaultAnalyticsPeriod.Week => StatisticsPreset.Week,
                DefaultAnalyticsPeriod.Quarter => StatisticsPreset.Quarter,
                _ => StatisticsPreset.Month
            };

            var daysBack = preset switch
            {
                StatisticsPreset.Week => 6,
                StatisticsPreset.Quarter => 89,
                _ => 29
            };

            var today = DateTime.Today;
            PeriodEnd = new DateTimeOffset(today);
            PeriodStart = new DateTimeOffset(today.AddDays(-daysBack));
            ActivePreset = preset;
        }
        finally
        {
            _suppressRefresh = false;
        }
    }

    public IReadOnlyList<ComparisonModeOption> ComparisonModes { get; }

    public BulkObservableCollection<CategoryFilterOption> FilterCategories { get; } = [];

    public BulkObservableCollection<AnalyticsMaterialRowViewModel> MaterialRows { get; } = [];

    public ObservableCollection<AnalyticsDimensionRowViewModel> DimensionRows { get; } = [];

    public StatisticsSortColumn SortColumn { get; private set; } = StatisticsSortColumn.CurrentQuantity;

    public bool SortDescending { get; private set; } = true;

    public event Action? VisualStateChanged;

    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            await LoadFilterCategoriesAsync();

            var start = (PeriodStart?.DateTime ?? DateTime.Today.AddDays(-29)).Date;
            var end = (PeriodEnd?.DateTime ?? DateTime.Today).Date;

            if (end < start)
            {
                _windowService.ShowNotification(
                    "Кінцева дата періоду не може бути раніше початкової.",
                    InfoBarSeverity.Warning);
                return;
            }

            var result = await _analyticsService.GetConsumptionAnalyticsAsync(start, end);
            if (result.IsFailure)
            {
                _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
                return;
            }

            _latestData = result.Value;
            RebuildAllViews();
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task ApplyPresetAsync(StatisticsPreset preset)
    {
        var today = DateTime.Today;
        var daysBack = preset switch
        {
            StatisticsPreset.Week => 6,
            StatisticsPreset.Quarter => 89,
            _ => 29
        };

        _suppressRefresh = true;
        try
        {
            ActivePreset = preset;
            PeriodEnd = new DateTimeOffset(today);
            PeriodStart = new DateTimeOffset(today.AddDays(-daysBack));
        }
        finally
        {
            _suppressRefresh = false;
        }

        VisualStateChanged?.Invoke();
        await RefreshAsync();
    }

    public void SelectDimensionTab(StatisticsDimensionTab tab)
    {
        if (SelectedDimensionTab == tab)
        {
            return;
        }

        SelectedDimensionTab = tab;
        RebuildDimensionBreakdown();
        VisualStateChanged?.Invoke();
    }

    public void ToggleSort(StatisticsSortColumn column)
    {
        if (SortColumn == column)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = column is StatisticsSortColumn.CurrentQuantity
                or StatisticsSortColumn.PreviousQuantity
                or StatisticsSortColumn.Delta;
        }

        RebuildMaterialsTable();
        VisualStateChanged?.Invoke();
    }

    public IWindowService WindowService => _windowService;

    public AnalyticsExportDimension ActiveExportDimension => SelectedDimensionTab switch
    {
        StatisticsDimensionTab.Category => AnalyticsExportDimension.Category,
        StatisticsDimensionTab.Assignee => AnalyticsExportDimension.Assignee,
        _ => AnalyticsExportDimension.Equipment
    };

    public string ActiveExportDimensionLabel => SelectedDimensionTab switch
    {
        StatisticsDimensionTab.Category => "За категоріями",
        StatisticsDimensionTab.Assignee => "За відповідальними",
        _ => "За технікою"
    };

    public string ExportPeriodSummary
    {
        get
        {
            var start = (PeriodStart?.DateTime ?? DateTime.Today.AddDays(-29)).Date;
            var end = (PeriodEnd?.DateTime ?? DateTime.Today).Date;
            return $"Період: {start:dd.MM.yyyy} – {end:dd.MM.yyyy}";
        }
    }

    public string ExportFilterSummary
    {
        get
        {
            var mode = CompareWithPrevious ? "З попереднім періодом" : "Без порівняння";
            var cat = SelectedFilterCategory?.Name ?? "Усі категорії";
            return $"Порівняння: {mode}  •  Категорія: {cat}";
        }
    }

    public async Task ExportPdfWithOptionsAsync(AnalyticsPdfExportOptions options)
    {
        var start = (PeriodStart?.DateTime ?? DateTime.Today.AddDays(-29)).Date;
        var end = (PeriodEnd?.DateTime ?? DateTime.Today).Date;
        var fileName = $"Аналітика_витрат_{start:yyyy-MM-dd}_{end:yyyy-MM-dd}";

        var path = await _windowService.ResolveExportSavePathAsync(
            fileName,
            "PDF документ",
            ".pdf",
            _settingsService.Current.DefaultExportDirectory);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var result = await _exportService.ExportAnalyticsPdfAsync(start, end, path, options);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Аналітичний звіт збережено у PDF: {path}", InfoBarSeverity.Success);
        if (_settingsService.Current.AutoOpenExportedFiles)
        {
            _windowService.OpenPathInShell(path);
        }
    }

    [RelayCommand]
    private async Task ExportPdfAsync()
    {
        var options = new AnalyticsPdfExportOptions(
            IncludeMaterialsTable: true,
            IncludeCategorySummary: true,
            IncludeDimensionBreakdown: true,
            ActiveDimension: ActiveExportDimension,
            CompareWithPrevious: CompareWithPrevious,
            CategoryId: SelectedFilterCategory?.CategoryId);

        await ExportPdfWithOptionsAsync(options);
    }

    [RelayCommand]
    private async Task ExportExcelAsync()
    {
        var start = (PeriodStart?.DateTime ?? DateTime.Today.AddDays(-29)).Date;
        var end = (PeriodEnd?.DateTime ?? DateTime.Today).Date;
        var fileName = $"Аналітика_витрат_{start:yyyy-MM-dd}_{end:yyyy-MM-dd}";

        var path = await _windowService.ResolveExportSavePathAsync(
            fileName,
            "Таблиця Excel",
            ".xlsx",
            _settingsService.Current.DefaultExportDirectory);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var result = await _exportService.ExportAnalyticsExcelAsync(start, end, path);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Аналітичний звіт збережено в Excel: {path}", InfoBarSeverity.Success);
        if (_settingsService.Current.AutoOpenExportedFiles)
        {
            _windowService.OpenPathInShell(path);
        }
    }

    partial void OnPeriodStartChanged(DateTimeOffset? value)
    {
        if (_suppressRefresh || !value.HasValue)
        {
            return;
        }

        ActivePreset = StatisticsPreset.Custom;
        VisualStateChanged?.Invoke();
        _ = RefreshAsync();
    }

    partial void OnPeriodEndChanged(DateTimeOffset? value)
    {
        if (_suppressRefresh || !value.HasValue)
        {
            return;
        }

        ActivePreset = StatisticsPreset.Custom;
        VisualStateChanged?.Invoke();
        _ = RefreshAsync();
    }

    partial void OnSelectedComparisonModeChanged(ComparisonModeOption? value)
    {
        if (_suppressRefresh || value is null)
        {
            return;
        }

        CompareWithPrevious = value.CompareWithPrevious;
        RebuildAllViews();
    }

    partial void OnSelectedFilterCategoryChanged(CategoryFilterOption? value)
    {
        if (_suppressRefresh)
        {
            return;
        }

        RebuildAllViews();
    }

    partial void OnMaterialSearchTextChanged(string value)
    {
        RebuildMaterialsTable();
    }

    private async Task LoadFilterCategoriesAsync()
    {
        var categories = await _dictionaryService.GetCategoriesAsync();

        if (FilterCategories.Count == categories.Count + 1)
        {
            var matches = true;
            for (var i = 0; i < categories.Count; i++)
            {
                var cat = categories[i];
                var existing = FilterCategories[i + 1];
                if (existing.CategoryId != cat.Id
                    || !string.Equals(existing.Name, cat.Name, StringComparison.Ordinal)
                    || !string.Equals(existing.ColorHex, cat.ColorHex, StringComparison.Ordinal))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                if (SelectedFilterCategory is null && FilterCategories.Count > 0)
                {
                    _suppressRefresh = true;
                    try
                    {
                        SelectedFilterCategory = FilterCategories[0];
                    }
                    finally
                    {
                        _suppressRefresh = false;
                    }
                }

                return;
            }
        }

        var currentCatId = SelectedFilterCategory?.CategoryId;

        _suppressRefresh = true;
        try
        {
            var options = new List<CategoryFilterOption>(categories.Count + 1);
            var allOption = new CategoryFilterOption(null, "Усі категорії", null, HasColorDot: false);
            options.Add(allOption);

            foreach (var c in categories)
            {
                options.Add(new CategoryFilterOption(c.Id, c.Name, c.ColorHex, HasColorDot: true));
            }

            FilterCategories.ReplaceAll(options);
            SelectedFilterCategory = options.FirstOrDefault(c => c.CategoryId == currentCatId) ?? allOption;
        }
        finally
        {
            _suppressRefresh = false;
        }
    }

    private void RebuildAllViews()
    {
        if (_latestData is null)
        {
            return;
        }

        var summary = _latestData.Summary;
        CurrentOrderCount = summary.CurrentOrderCount;
        UniqueMaterialsCount = summary.UniqueMaterialsUsedCount;
        EquipmentInvolvedCount = summary.EquipmentInvolvedCount;

        if (CompareWithPrevious)
        {
            var pct = summary.OrderCountPercentChange is decimal p
                ? $", {(p > 0m ? "+" : string.Empty)}{p.ToString("0.0", UkCulture)}%"
                : summary.CurrentOrderCount > 0 ? ", нове" : string.Empty;

            PreviousOrderComparisonText = $"(попередній період: {summary.PreviousOrderCount}{pct})";
        }
        else
        {
            PreviousOrderComparisonText = string.Empty;
        }

        CurrentPeriodLegend = $"Поточний період ({summary.CurrentPeriodStart:dd.MM}–{summary.CurrentPeriodEnd:dd.MM})";
        PreviousPeriodLegend = $"Попередній період ({summary.PreviousPeriodStart:dd.MM}–{summary.PreviousPeriodEnd:dd.MM})";

        RebuildMaterialsTable();
        RebuildDimensionBreakdown();
        VisualStateChanged?.Invoke();
    }

    private void RebuildMaterialsTable()
    {
        _ = RebuildMaterialsTableAsync();
    }

    private async Task RebuildMaterialsTableAsync()
    {
        _materialsFilterCts?.Cancel();
        _materialsFilterCts?.Dispose();
        var cts = new CancellationTokenSource();
        _materialsFilterCts = cts;
        var ct = cts.Token;

        var data = _latestData;
        if (data is null)
        {
            MaterialRows.ReplaceAll([]);
            MaterialCountLabel = "Усі 0 позицій";
            IsTableEmpty = true;
            return;
        }

        var catId = SelectedFilterCategory?.CategoryId;
        var search = MaterialSearchText?.Trim();
        var compareWithPrevious = CompareWithPrevious;
        var sortColumn = SortColumn;
        var sortDescending = SortDescending;

        try
        {
            var rows = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                IEnumerable<MaterialConsumptionRowDto> query = data.Materials;

                if (!compareWithPrevious)
                {
                    query = query.Where(m => m.CurrentQuantity > 0m);
                }

                if (catId.HasValue)
                {
                    query = query.Where(m => m.CategoryId == catId.Value);
                }

                if (!string.IsNullOrWhiteSpace(search))
                {
                    query = query.Where(m =>
                        m.MaterialName.Contains(search, StringComparison.OrdinalIgnoreCase)
                        || m.CategoryName.Contains(search, StringComparison.OrdinalIgnoreCase));
                }

                query = (sortColumn, sortDescending) switch
                {
                    (StatisticsSortColumn.Name, false) => query.OrderBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Name, true) => query.OrderByDescending(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Category, false) => query.OrderBy(m => m.CategoryName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Category, true) => query.OrderByDescending(m => m.CategoryName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Unit, false) => query.OrderBy(m => m.UnitShortName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Unit, true) => query.OrderByDescending(m => m.UnitShortName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.PreviousQuantity, false) => query.OrderBy(m => m.PreviousQuantity).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.PreviousQuantity, true) => query.OrderByDescending(m => m.PreviousQuantity).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Delta, false) => query.OrderBy(m => m.AbsoluteDelta).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (StatisticsSortColumn.Delta, true) => query.OrderByDescending(m => m.AbsoluteDelta).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    (_, false) => query.OrderBy(m => m.CurrentQuantity).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase),
                    _ => query.OrderByDescending(m => m.CurrentQuantity).ThenBy(m => m.MaterialName, StringComparer.OrdinalIgnoreCase)
                };

                var list = new List<AnalyticsMaterialRowViewModel>();
                foreach (var dto in query)
                {
                    ct.ThrowIfCancellationRequested();
                    list.Add(new AnalyticsMaterialRowViewModel(dto, compareWithPrevious));
                }

                return list;
            }, ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            MaterialRows.ReplaceAll(rows);
            MaterialCountLabel = $"Усі {MaterialRows.Count} позицій";
            IsTableEmpty = MaterialRows.Count == 0;
        }
        catch (OperationCanceledException)
        {
            // Скасовано новішою зміною фільтра або сортування.
        }
    }

    private void RebuildDimensionBreakdown()
    {
        DimensionRows.Clear();
        if (_latestData is null)
        {
            EquipmentTabLabel = "За технікою (0)";
            CategoryTabLabel = "За категоріями (0)";
            AssigneeTabLabel = "За відповідальними (0)";
            IsDimensionsEmpty = true;
            return;
        }

        var catId = SelectedFilterCategory?.CategoryId;

        var filteredEquip = FilterDimensionGroups(_latestData.ByEquipment, catId);
        var filteredCats = _latestData.ByCategory
            .Where(c => !catId.HasValue || c.CategoryId == catId.Value)
            .ToList();
        var filteredAssignees = FilterDimensionGroups(_latestData.ByAssignee, catId);

        EquipmentTabLabel = $"За технікою ({filteredEquip.Count})";
        CategoryTabLabel = $"За категоріями ({filteredCats.Count})";
        AssigneeTabLabel = $"За відповідальними ({filteredAssignees.Count})";

        switch (SelectedDimensionTab)
        {
            case StatisticsDimensionTab.Equipment:
                PopulateDimensionRows(filteredEquip);
                break;

            case StatisticsDimensionTab.Category:
                PopulateCategoryRows(filteredCats);
                break;

            case StatisticsDimensionTab.Assignee:
                PopulateDimensionRows(filteredAssignees);
                break;
        }

        IsDimensionsEmpty = DimensionRows.Count == 0;
    }

    private List<(string Name, int CurrentOrders, int PreviousOrders, List<MaterialConsumptionRowDto> Rows)> FilterDimensionGroups(
        IReadOnlyList<DimensionConsumptionGroupDto> groups,
        int? categoryId)
    {
        var list = new List<(string, int, int, List<MaterialConsumptionRowDto>)>();
        foreach (var g in groups)
        {
            var rows = categoryId.HasValue
                ? g.Materials.Where(m => m.CategoryId == categoryId.Value).ToList()
                : g.Materials.ToList();

            if (!CompareWithPrevious)
            {
                rows = rows.Where(m => m.CurrentQuantity > 0m).ToList();
            }

            if (categoryId.HasValue && rows.Count == 0)
            {
                continue;
            }

            list.Add((g.DimensionName, g.CurrentOrderCount, g.PreviousOrderCount, rows));
        }

        return list;
    }

    private void PopulateDimensionRows(
        List<(string Name, int CurrentOrders, int PreviousOrders, List<MaterialConsumptionRowDto> Rows)> groups)
    {
        var maxMetric = groups.Count == 0
            ? 0
            : groups.Max(g => Math.Max(
                g.Rows.Count(r => r.CurrentQuantity > 0m),
                CompareWithPrevious ? g.Rows.Count(r => r.PreviousQuantity > 0m) : 0));

        foreach (var g in groups)
        {
            var curCount = g.Rows.Count(r => r.CurrentQuantity > 0m);
            var prevCount = g.Rows.Count(r => r.PreviousQuantity > 0m);

            var curRatio = maxMetric <= 0 ? 0.0 : (double)curCount / maxMetric;
            var prevRatio = maxMetric <= 0 ? 0.0 : (double)prevCount / maxMetric;

            var details = BuildDetailLines(g.Rows);
            var meta = $"{g.CurrentOrders} відомостей • {curCount} поз.";

            DimensionRows.Add(new AnalyticsDimensionRowViewModel(
                g.Name,
                meta,
                colorHex: null,
                curCount,
                prevCount,
                curRatio,
                prevRatio,
                CompareWithPrevious,
                details));
        }
    }

    private void PopulateCategoryRows(List<CategoryConsumptionGroupDto> categories)
    {
        var maxMetric = categories.Count == 0
            ? 0
            : categories.Max(c => Math.Max(
                c.Materials.Count(r => r.CurrentQuantity > 0m),
                CompareWithPrevious ? c.Materials.Count(r => r.PreviousQuantity > 0m) : 0));

        foreach (var c in categories)
        {
            var rows = CompareWithPrevious
                ? c.Materials
                : c.Materials.Where(r => r.CurrentQuantity > 0m).ToList();

            var curCount = rows.Count(r => r.CurrentQuantity > 0m);
            var prevCount = rows.Count(r => r.PreviousQuantity > 0m);

            var curRatio = maxMetric <= 0 ? 0.0 : (double)curCount / maxMetric;
            var prevRatio = maxMetric <= 0 ? 0.0 : (double)prevCount / maxMetric;

            var details = BuildDetailLines(rows);
            var meta = $"{curCount} поз.";

            DimensionRows.Add(new AnalyticsDimensionRowViewModel(
                c.CategoryName,
                meta,
                c.CategoryColorHex,
                curCount,
                prevCount,
                curRatio,
                prevRatio,
                CompareWithPrevious,
                details));
        }
    }

    private IReadOnlyList<AnalyticsDimensionDetailLineViewModel> BuildDetailLines(
        IReadOnlyList<MaterialConsumptionRowDto> rows)
    {
        var details = new List<AnalyticsDimensionDetailLineViewModel>(rows.Count);
        foreach (var r in rows)
        {
            var cur = StockMaterialRowViewModel.FormatQuantity(r.CurrentQuantity, r.DecimalPlaces);
            var text = CompareWithPrevious
                ? $"{r.MaterialName} — {cur} {r.UnitShortName} (було {StockMaterialRowViewModel.FormatQuantity(r.PreviousQuantity, r.DecimalPlaces)} {r.UnitShortName})"
                : $"{r.MaterialName} — {cur} {r.UnitShortName}";

            details.Add(new AnalyticsDimensionDetailLineViewModel(text));
        }

        return details;
    }
}

