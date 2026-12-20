using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Helpers;
using Warehouse.Services;

namespace Warehouse.ViewModels;

public sealed partial class StockViewModel : ObservableObject
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    private readonly IStockService _stockService;
    private readonly IDictionaryService _dictionaryService;
    private readonly IStockUndoRedoService _undoRedoService;
    private readonly IExportService _exportService;
    private readonly ISettingsService _settingsService;
    private readonly IWindowService _windowService;

    private readonly Dictionary<int, decimal> _sessionBaselineQuantities = [];
    private readonly HashSet<int> _collapsedCategoryIds = [];
    private readonly HashSet<int> _selectedMaterialIds = [];
    private List<StockCategoryRowViewModel> _allCategoryGroups = [];
    private List<StockCategoryRowViewModel> _categoryGroups = [];
    private IReadOnlyList<CategoryDto> _allCategories = [];
    private IReadOnlyList<MeasurementUnitDto> _allUnits = [];
    private CancellationTokenSource? _filterCts;
    private int? _selectionAnchorMaterialId;
    private bool _hasAppliedInitialCollapseSetting;
    private bool _isInitializing;
    private bool _suppressFilterReload;
    private bool _isUpdatingSelectAll;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private CategoryFilterOption? _selectedFilterCategory;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private bool _areAllExpanded = true;

    [ObservableProperty]
    private bool _isAllSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(BulkMoveButtonText))]
    private int _selectedCount;

    [ObservableProperty]
    private bool _canUndo;

    [ObservableProperty]
    private bool _canRedo;

    [ObservableProperty]
    private string _undoTooltip = "Скасувати (Ctrl+Z)";

    [ObservableProperty]
    private string _redoTooltip = "Повторити (Ctrl+Y)";

    public StockViewModel(
        IStockService stockService,
        IDictionaryService dictionaryService,
        IStockUndoRedoService undoRedoService,
        IExportService exportService,
        ISettingsService settingsService,
        IWindowService windowService)
    {
        _stockService = stockService;
        _dictionaryService = dictionaryService;
        _undoRedoService = undoRedoService;
        _exportService = exportService;
        _settingsService = settingsService;
        _windowService = windowService;

        _undoRedoService.StateChanged += OnUndoRedoStateChanged;
        SyncUndoRedoState();
    }

    public BulkObservableCollection<StockRowViewModel> VisibleRows { get; } = [];

    public BulkObservableCollection<CategoryFilterOption> FilterCategories { get; } = [];

    public IReadOnlyList<CategoryDto> AllCategories => _allCategories;

    public IReadOnlyList<MeasurementUnitDto> AllUnits => _allUnits;

    public bool HasSelection => SelectedCount > 0;

    public string BulkMoveButtonText => $"Перенести ({SelectedCount})";

    public IStockService StockService => _stockService;

    public IDictionaryService DictionaryService => _dictionaryService;

    public IWindowService WindowService => _windowService;

    public async Task InitializeAsync()
    {
        if (_isInitializing)
        {
            return;
        }

        _isInitializing = true;
        try
        {
            await RefreshAsync();
        }
        finally
        {
            _isInitializing = false;
        }
    }

    public async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            _allCategories = await _dictionaryService.GetCategoriesAsync();
            _allUnits = await _dictionaryService.GetUnitsAsync();
            if (!_hasAppliedInitialCollapseSetting)
            {
                _hasAppliedInitialCollapseSetting = true;
                if (_settingsService.Current.CollapseCategoriesOnStartup)
                {
                    foreach (var cat in _allCategories)
                    {
                        _collapsedCategoryIds.Add(cat.Id);
                    }
                }
            }

            RebuildFilterCategories();

            var catalog = await _stockService.GetCatalogAsync();

            var unitsByRoot = _allUnits
                .GroupBy(u => u.RootUnitId)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<MeasurementUnitDto>)g
                        .OrderBy(u => u.BaseUnitId.HasValue ? 1 : 0)
                        .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList());

            var unitRootLookup = _allUnits.ToDictionary(u => u.Id, u => u.RootUnitId);

            var groups = new List<StockCategoryRowViewModel>(catalog.Count);
            var existingMaterialIds = new HashSet<int>();

            foreach (var group in catalog)
            {
                var children = new List<StockMaterialRowViewModel>(group.Materials.Count);
                foreach (var mat in group.Materials)
                {
                    existingMaterialIds.Add(mat.Id);
                    _sessionBaselineQuantities.TryAdd(mat.Id, mat.Quantity);

                    var compatible = unitRootLookup.TryGetValue(mat.UnitId, out var rootId)
                        && unitsByRoot.TryGetValue(rootId, out var compList)
                            ? compList
                            : [];

                    var rowVm = new StockMaterialRowViewModel(
                        mat.Id,
                        mat.Name,
                        mat.CategoryId,
                        mat.CategoryColorHex,
                        mat.UnitId,
                        mat.UnitShortName,
                        mat.UnitDecimalPlaces,
                        mat.Quantity,
                        _sessionBaselineQuantities[mat.Id],
                        mat.CanDelete,
                        compatible,
                        OnMaterialSelectionChanged);

                    rowVm.IsSelected = _selectedMaterialIds.Contains(mat.Id);
                    children.Add(rowVm);
                }

                var isExpanded = !_collapsedCategoryIds.Contains(group.CategoryId);
                groups.Add(new StockCategoryRowViewModel(
                    group.CategoryId,
                    group.CategoryName,
                    group.CategoryColorHex,
                    group.SortOrder,
                    isExpanded,
                    children));
            }

            _selectedMaterialIds.IntersectWith(existingMaterialIds);
            _allCategoryGroups = groups;

            await ApplyFilterAsync(debounceMs: 0);
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!_isInitializing && !_suppressFilterReload)
        {
            _ = ApplyFilterAsync(debounceMs: 120);
        }
    }

    partial void OnSelectedFilterCategoryChanged(CategoryFilterOption? value)
    {
        if (!_isInitializing && !_suppressFilterReload)
        {
            _ = ApplyFilterAsync(debounceMs: 0);
        }
    }

    private async Task ApplyFilterAsync(int debounceMs)
    {
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        var cts = new CancellationTokenSource();
        _filterCts = cts;
        var ct = cts.Token;

        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, ct);
            }

            var selectedCategoryId = SelectedFilterCategory?.CategoryId;
            var search = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
            var allGroups = _allCategoryGroups;
            var collapsedIds = _collapsedCategoryIds.ToHashSet();

            var (filteredGroups, nextRows) = await Task.Run(
                () => FilterGroupsAndRows(allGroups, collapsedIds, selectedCategoryId, search, ct),
                ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _categoryGroups = filteredGroups;
            VisibleRows.ReplaceAll(nextRows);

            IsEmpty = VisibleRows.Count == 0;
            AreAllExpanded = _categoryGroups.Count == 0 || _categoryGroups.All(g => g.IsExpanded);
            UpdateSelectionSummary();
            SyncUndoRedoState();
        }
        catch (OperationCanceledException)
        {
            // Скасовано новішою зміною фільтра.
        }
    }

    private static (List<StockCategoryRowViewModel> Groups, List<StockRowViewModel> Rows) FilterGroupsAndRows(
        List<StockCategoryRowViewModel> allGroups,
        HashSet<int> collapsedIds,
        int? selectedCategoryId,
        string? search,
        CancellationToken ct)
    {
        var hasSearch = !string.IsNullOrEmpty(search);
        var filteredGroups = new List<StockCategoryRowViewModel>(selectedCategoryId.HasValue ? 1 : allGroups.Count);
        var rows = new List<StockRowViewModel>(hasSearch ? 64 : allGroups.Count * 8);

        foreach (var group in allGroups)
        {
            ct.ThrowIfCancellationRequested();

            if (selectedCategoryId.HasValue && group.CategoryId != selectedCategoryId.Value)
            {
                continue;
            }

            var isExpanded = !collapsedIds.Contains(group.CategoryId);
            StockCategoryRowViewModel targetGroup;

            if (hasSearch)
            {
                var matchingChildren = group.Children
                    .Where(m => m.Name.Contains(search!, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matchingChildren.Count == 0)
                {
                    continue;
                }

                targetGroup = new StockCategoryRowViewModel(
                    group.CategoryId,
                    group.Name,
                    group.ColorHex,
                    group.SortOrder,
                    isExpanded,
                    matchingChildren,
                    null,
                    null);
            }
            else
            {
                group.IsExpanded = isExpanded;
                targetGroup = group;
            }

            filteredGroups.Add(targetGroup);
            rows.Add(targetGroup);

            if (targetGroup.IsExpanded)
            {
                foreach (var child in targetGroup.Children)
                {
                    rows.Add(child);
                }
            }
        }

        return (filteredGroups, rows);
    }

    [RelayCommand]
    private void ToggleExpandAll()
    {
        var shouldExpand = !AreAllExpanded;
        _collapsedCategoryIds.Clear();

        foreach (var group in _categoryGroups)
        {
            group.IsExpanded = shouldExpand;
            if (!shouldExpand)
            {
                _collapsedCategoryIds.Add(group.CategoryId);
            }
        }

        AreAllExpanded = shouldExpand;
        RebuildVisibleRows();
    }

    public void ToggleCategoryExpand(StockCategoryRowViewModel categoryRow)
    {
        categoryRow.IsExpanded = !categoryRow.IsExpanded;
        if (categoryRow.IsExpanded)
        {
            _collapsedCategoryIds.Remove(categoryRow.CategoryId);
        }
        else
        {
            _collapsedCategoryIds.Add(categoryRow.CategoryId);
        }

        AreAllExpanded = _categoryGroups.All(g => g.IsExpanded);
        RebuildVisibleRows();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _selectionAnchorMaterialId = null;
        SetAllSelected(false);
    }

    public void HandleMaterialSelectionClick(
        StockMaterialRowViewModel clickedRow,
        bool isShiftHeld,
        bool isCtrlHeld,
        bool isCheckboxClick)
    {
        var visibleMaterials = VisibleRows.OfType<StockMaterialRowViewModel>().ToList();
        var clickedIndex = visibleMaterials.FindIndex(m => m.MaterialId == clickedRow.MaterialId);

        if (isShiftHeld && _selectionAnchorMaterialId.HasValue && clickedIndex >= 0)
        {
            var anchorIndex = visibleMaterials.FindIndex(m => m.MaterialId == _selectionAnchorMaterialId.Value);
            if (anchorIndex >= 0)
            {
                var from = Math.Min(anchorIndex, clickedIndex);
                var to = Math.Max(anchorIndex, clickedIndex);

                _isUpdatingSelectAll = true;
                try
                {
                    if (!isCtrlHeld)
                    {
                        _selectedMaterialIds.Clear();
                        foreach (var mat in _categoryGroups.SelectMany(g => g.Children))
                        {
                            mat.IsSelected = false;
                        }
                    }

                    for (var i = from; i <= to; i++)
                    {
                        var item = visibleMaterials[i];
                        item.IsSelected = true;
                        _selectedMaterialIds.Add(item.MaterialId);
                    }
                }
                finally
                {
                    _isUpdatingSelectAll = false;
                }

                UpdateSelectionSummary();
                return;
            }
        }

        if (isCheckboxClick || isCtrlHeld || isShiftHeld)
        {
            var nextState = !clickedRow.IsSelected;
            _isUpdatingSelectAll = true;
            try
            {
                clickedRow.IsSelected = nextState;
                if (nextState)
                {
                    _selectedMaterialIds.Add(clickedRow.MaterialId);
                }
                else
                {
                    _selectedMaterialIds.Remove(clickedRow.MaterialId);
                }
            }
            finally
            {
                _isUpdatingSelectAll = false;
            }

            _selectionAnchorMaterialId = clickedRow.MaterialId;
            UpdateSelectionSummary();
        }
    }

    public void ClearAllDragIndicators()
    {
        foreach (var row in VisibleRows)
        {
            row.IsDragOver = false;
        }
    }

    public void SetAllSelected(bool selected)
    {
        if (_isUpdatingSelectAll)
        {
            return;
        }

        _isUpdatingSelectAll = true;
        try
        {
            _selectedMaterialIds.Clear();
            foreach (var mat in _categoryGroups.SelectMany(g => g.Children))
            {
                mat.IsSelected = selected;
                if (selected)
                {
                    _selectedMaterialIds.Add(mat.MaterialId);
                }
            }

            IsAllSelected = selected;
            SelectedCount = _selectedMaterialIds.Count;
        }
        finally
        {
            _isUpdatingSelectAll = false;
        }
    }

    public IReadOnlyList<int> GetDragMaterialIds(StockMaterialRowViewModel draggedRow)
    {
        if (draggedRow.IsSelected && _selectedMaterialIds.Count > 1)
        {
            return _selectedMaterialIds.ToList();
        }

        return [draggedRow.MaterialId];
    }

    public async Task IncrementMaterialAsync(StockMaterialRowViewModel row)
    {
        var step = 1m;
        var result = await _stockService.AdjustQuantityAsync(row.MaterialId, row.Quantity + step);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        ApplyUpdatedQuantity(row, result.Value.Quantity);
    }

    public async Task DecrementMaterialAsync(StockMaterialRowViewModel row)
    {
        var target = Math.Max(0m, row.Quantity - 1m);
        if (target == row.Quantity)
        {
            return;
        }

        var result = await _stockService.AdjustQuantityAsync(row.MaterialId, target);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        ApplyUpdatedQuantity(row, result.Value.Quantity);
    }

    public async Task<string> CommitInlineQuantityAsync(StockMaterialRowViewModel row, string rawText)
    {
        if (!TryParseDecimal(rawText, out var parsed) || parsed < 0m)
        {
            _windowService.ShowNotification("Введіть коректне невід'ємне число.", InfoBarSeverity.Warning);
            return row.QuantityText;
        }

        var rounded = Math.Round(parsed, row.UnitDecimalPlaces, MidpointRounding.AwayFromZero);
        if (rounded == row.Quantity)
        {
            return row.QuantityText;
        }

        var result = await _stockService.AdjustQuantityAsync(row.MaterialId, rounded);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return row.QuantityText;
        }

        ApplyUpdatedQuantity(row, result.Value.Quantity);
        return row.QuantityText;
    }

    public async Task ChangeMaterialUnitInlineAsync(StockMaterialRowViewModel row, MeasurementUnitDto newUnit)
    {
        if (newUnit.Id == row.UnitId)
        {
            return;
        }

        var result = await _stockService.UpdateMaterialAsync(
            row.MaterialId,
            new UpdateMaterialRequest(row.Name, row.CategoryId, newUnit.Id));

        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            await RefreshAsync();
            return;
        }

        // Оновлюємо базовий залишок сесії для нової одиниці, щоб уникнути хибного порівняння між м та см
        _sessionBaselineQuantities[row.MaterialId] = result.Value.Quantity;
        await RefreshAsync();
    }

    public async Task RevertMaterialRowAsync(StockMaterialRowViewModel row)
    {
        if (!row.CanRevertRow)
        {
            return;
        }

        var result = await _stockService.AdjustQuantityAsync(
            row.MaterialId,
            row.SessionInitialQuantity,
            "Відкат рядка до початкового значення сесії");

        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        ApplyUpdatedQuantity(row, result.Value.Quantity);
    }

    public async Task DeleteMaterialAsync(StockMaterialRowViewModel row)
    {
        if (!row.CanDelete)
        {
            _windowService.ShowNotification(row.DeleteTooltip, InfoBarSeverity.Warning);
            return;
        }

        var result = await _stockService.DeleteMaterialAsync(row.MaterialId);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _selectedMaterialIds.Remove(row.MaterialId);
        _sessionBaselineQuantities.Remove(row.MaterialId);
        _windowService.ShowNotification($"Матеріал «{row.Name}» видалено.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    public async Task ReorderCategoriesAsync(int draggedCategoryId, int targetCategoryId)
    {
        if (draggedCategoryId == targetCategoryId)
        {
            return;
        }

        var orderedIds = _allCategories
            .OrderBy(c => c.SortOrder)
            .Select(c => c.Id)
            .ToList();

        var oldIndex = orderedIds.IndexOf(draggedCategoryId);
        var newIndex = orderedIds.IndexOf(targetCategoryId);
        if (oldIndex < 0 || newIndex < 0)
        {
            return;
        }

        orderedIds.RemoveAt(oldIndex);
        orderedIds.Insert(newIndex, draggedCategoryId);

        var result = await _dictionaryService.ReorderCategoriesAsync(orderedIds);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        await RefreshAsync();
    }

    public async Task MoveMaterialsToCategoryAsync(IReadOnlyCollection<int> materialIds, int targetCategoryId)
    {
        if (materialIds.Count == 0)
        {
            return;
        }

        var result = await _stockService.MoveMaterialsToCategoryAsync(materialIds, targetCategoryId);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        if (result.Value > 0)
        {
            var catName = _allCategories.FirstOrDefault(c => c.Id == targetCategoryId)?.Name ?? string.Empty;
            _selectedMaterialIds.Clear();
            _windowService.ShowNotification(
                $"Перенесено позицій ({result.Value}) до категорії «{catName}».",
                InfoBarSeverity.Success);
            await RefreshAsync();
        }
    }

    public async Task MoveSelectedMaterialsToCategoryAsync(int targetCategoryId)
    {
        if (_selectedMaterialIds.Count == 0)
        {
            return;
        }

        await MoveMaterialsToCategoryAsync(_selectedMaterialIds.ToList(), targetCategoryId);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        var result = await _undoRedoService.UndoAsync();
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Скасовано: {result.Value}", InfoBarSeverity.Informational);
        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private async Task RedoAsync()
    {
        var result = await _undoRedoService.RedoAsync();
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Повторено: {result.Value}", InfoBarSeverity.Informational);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ExportPdfAsync()
    {
        var fileName = $"Залишки_складу_{DateTime.Now:yyyy-MM-dd}";
        var path = await _windowService.ResolveExportSavePathAsync(
            fileName,
            "PDF документ",
            ".pdf",
            _settingsService.Current.DefaultExportDirectory);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var result = await _exportService.ExportStockPdfAsync(path, BuildCurrentFilter());
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Відомість залишків збережено у PDF: {path}", InfoBarSeverity.Success);
        if (_settingsService.Current.AutoOpenExportedFiles)
        {
            _windowService.OpenPathInShell(path);
        }
    }

    [RelayCommand]
    private async Task ExportExcelAsync()
    {
        var fileName = $"Залишки_складу_{DateTime.Now:yyyy-MM-dd}";
        var path = await _windowService.ResolveExportSavePathAsync(
            fileName,
            "Таблиця Excel",
            ".xlsx",
            _settingsService.Current.DefaultExportDirectory);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var result = await _exportService.ExportStockExcelAsync(path, BuildCurrentFilter());
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Відомість залишків збережено в Excel: {path}", InfoBarSeverity.Success);
        if (_settingsService.Current.AutoOpenExportedFiles)
        {
            _windowService.OpenPathInShell(path);
        }
    }

    public static bool TryParseDecimal(string? input, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var normalized = input.Trim().Replace(" ", string.Empty).Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private StockFilter BuildCurrentFilter() =>
        new(
            SearchText: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
            CategoryId: SelectedFilterCategory?.CategoryId);

    private void ApplyUpdatedQuantity(StockMaterialRowViewModel row, decimal newQuantity)
    {
        row.Quantity = newQuantity;
        var parentGroup = _categoryGroups.FirstOrDefault(g => g.CategoryId == row.CategoryId);
        parentGroup?.RefreshSummary();
    }

    private void RebuildFilterCategories()
    {
        // Не перебудовуємо список фільтра, якщо категорії не змінилися.
        if (FilterCategories.Count == _allCategories.Count + 1)
        {
            var matches = true;
            for (var i = 0; i < _allCategories.Count; i++)
            {
                var cat = _allCategories[i];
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
                    _suppressFilterReload = true;
                    try
                    {
                        SelectedFilterCategory = FilterCategories[0];
                    }
                    finally
                    {
                        _suppressFilterReload = false;
                    }
                }

                return;
            }
        }

        var currentSelectedId = SelectedFilterCategory?.CategoryId;

        _suppressFilterReload = true;
        try
        {
            var options = new List<CategoryFilterOption>(_allCategories.Count + 1);
            var allOption = new CategoryFilterOption(null, "Усі категорії", null, HasColorDot: false);
            options.Add(allOption);

            foreach (var cat in _allCategories)
            {
                options.Add(new CategoryFilterOption(cat.Id, cat.Name, cat.ColorHex, HasColorDot: true));
            }

            FilterCategories.ReplaceAll(options);
            SelectedFilterCategory = options.FirstOrDefault(c => c.CategoryId == currentSelectedId) ?? allOption;
        }
        finally
        {
            _suppressFilterReload = false;
        }
    }

    private void RebuildVisibleRows()
    {
        var rows = new List<StockRowViewModel>(_categoryGroups.Count * 8);

        foreach (var group in _categoryGroups)
        {
            rows.Add(group);
            if (group.IsExpanded)
            {
                foreach (var child in group.Children)
                {
                    rows.Add(child);
                }
            }
        }

        VisibleRows.ReplaceAll(rows);
        IsEmpty = VisibleRows.Count == 0;
        AreAllExpanded = _categoryGroups.Count == 0 || _categoryGroups.All(g => g.IsExpanded);
    }

    private void OnMaterialSelectionChanged(StockMaterialRowViewModel row)
    {
        if (_isUpdatingSelectAll)
        {
            return;
        }

        if (row.IsSelected)
        {
            _selectedMaterialIds.Add(row.MaterialId);
        }
        else
        {
            _selectedMaterialIds.Remove(row.MaterialId);
        }

        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var totalMaterials = _categoryGroups.Sum(g => g.Children.Count);
        SelectedCount = _selectedMaterialIds.Count;

        _isUpdatingSelectAll = true;
        try
        {
            IsAllSelected = totalMaterials > 0 && _selectedMaterialIds.Count == totalMaterials;
        }
        finally
        {
            _isUpdatingSelectAll = false;
        }
    }

    private void OnUndoRedoStateChanged(object? sender, EventArgs e)
    {
        if (_windowService.DispatcherQueue is { HasThreadAccess: false } dq)
        {
            dq.TryEnqueue(SyncUndoRedoState);
            return;
        }

        SyncUndoRedoState();
    }

    private void SyncUndoRedoState()
    {
        CanUndo = _undoRedoService.CanUndo;
        CanRedo = _undoRedoService.CanRedo;

        UndoTooltip = CanUndo && !string.IsNullOrWhiteSpace(_undoRedoService.UndoDescription)
            ? $"Скасувати (Ctrl+Z): {_undoRedoService.UndoDescription}"
            : "Скасувати (Ctrl+Z)";

        RedoTooltip = CanRedo && !string.IsNullOrWhiteSpace(_undoRedoService.RedoDescription)
            ? $"Повторити (Ctrl+Y): {_undoRedoService.RedoDescription}"
            : "Повторити (Ctrl+Y)";

        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }
}

