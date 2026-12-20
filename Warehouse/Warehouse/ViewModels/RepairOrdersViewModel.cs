using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using Microsoft.UI.Xaml.Controls;
using FluentSymbol = FluentIcons.Common.Symbol;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Export;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Contracts.Stock;
using Warehouse.Core.Domain.Enums;
using Warehouse.Services;

namespace Warehouse.ViewModels;

public enum PostCloseAction
{
    None = 0,
    ExportPdf = 1,
    ExportExcel = 2,
    Print = 3
}

public enum RepairOrderListTab
{
    Active = 0,
    Closed = 1,
    Archive = 2
}

public enum RepairOrderSortColumn
{
    CreatedAt = 0,
    ClosedAt = 1
}

public sealed partial class RepairOrdersViewModel : ObservableObject
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    private readonly IRepairOrderService _repairOrderService;
    private readonly IRepairOrderArchiveService _archiveService;
    private readonly IStockService _stockService;
    private readonly IDictionaryService _dictionaryService;
    private readonly IExportService _exportService;
    private readonly ISettingsService _settingsService;
    private readonly IWindowService _windowService;

    private IReadOnlyList<MeasurementUnitDto> _allUnits = [];
    private Dictionary<int, IReadOnlyList<MeasurementUnitDto>> _compatibleUnitsByRoot = [];
    private Dictionary<int, MeasurementUnitDto> _unitsById = [];
    private List<StockPickerMaterialViewModel> _allPickerMaterials = [];
    private List<string> _allAssigneeNames = [];
    private List<string> _allEquipmentNames = [];
    private bool _suppressListRefresh;
    private bool _suppressPickerFilter;
    private bool _suppressDirtyTracking;

    #region Стан навігації та списку

    [ObservableProperty]
    public partial bool IsEditorOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActiveOrders))]
    [NotifyPropertyChangedFor(nameof(ShowClosedOrders))]
    [NotifyPropertyChangedFor(nameof(ShowArchiveOrders))]
    public partial RepairOrderListTab ActiveTab { get; set; } = RepairOrderListTab.Active;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CreatedSortGlyph))]
    [NotifyPropertyChangedFor(nameof(ClosedSortGlyph))]
    public partial RepairOrderSortColumn SortColumn { get; set; } = RepairOrderSortColumn.CreatedAt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CreatedSortGlyph))]
    [NotifyPropertyChangedFor(nameof(ClosedSortGlyph))]
    public partial bool SortDescending { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchText))]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDateFilter))]
    public partial DateTimeOffset? DateFrom { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDateFilter))]
    public partial DateTimeOffset? DateTo { get; set; }

    [ObservableProperty]
    public partial bool IsListEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    #endregion

    #region Стан редактора

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    public partial string OrderNumber { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    [NotifyPropertyChangedFor(nameof(ShowEditableNotes))]
    [NotifyPropertyChangedFor(nameof(ShowReadOnlyNotes))]
    [NotifyPropertyChangedFor(nameof(ShowNotesField))]
    [NotifyPropertyChangedFor(nameof(IsClosed))]
    [NotifyPropertyChangedFor(nameof(CanSwitchToEditMode))]
    [NotifyPropertyChangedFor(nameof(CanUnarchiveCurrentOrder))]
    [NotifyPropertyChangedFor(nameof(IsDraftState))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    public partial RepairOrderStatus OrderStatus { get; set; } = RepairOrderStatus.Active;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(CanUnarchiveCurrentOrder))]
    public partial bool IsOrderArchived { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    [NotifyPropertyChangedFor(nameof(ShowEditableNotes))]
    [NotifyPropertyChangedFor(nameof(ShowReadOnlyNotes))]
    [NotifyPropertyChangedFor(nameof(ShowNotesField))]
    [NotifyPropertyChangedFor(nameof(CanSwitchToEditMode))]
    [NotifyPropertyChangedFor(nameof(IsDraftState))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    public partial bool IsReadOnlyView { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftState))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    public partial bool HasUnsavedChanges { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOrderNotes))]
    [NotifyPropertyChangedFor(nameof(ShowReadOnlyNotes))]
    [NotifyPropertyChangedFor(nameof(ShowNotesField))]
    public partial string OrderNotes { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotesChevronSymbol))]
    [NotifyPropertyChangedFor(nameof(NotesExpandTooltip))]
    public partial bool IsNotesExpanded { get; set; }

    [ObservableProperty]
    public partial string CreatedAtText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClosedAt))]
    public partial string ClosedAtText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AssigneeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EquipmentText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditorItemSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasAnyShortage { get; set; }

    [ObservableProperty]
    public partial string ShortageSummaryBanner { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEditorLinesEmpty { get; set; }

    [ObservableProperty]
    public partial string PickerSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial CategoryFilterOption? SelectedPickerCategory { get; set; }

    [ObservableProperty]
    public partial bool IsPickerEmpty { get; set; }

    #endregion

    public RepairOrdersViewModel(
        IRepairOrderService repairOrderService,
        IRepairOrderArchiveService archiveService,
        IStockService stockService,
        IDictionaryService dictionaryService,
        IExportService exportService,
        ISettingsService settingsService,
        IWindowService windowService)
    {
        _repairOrderService = repairOrderService;
        _archiveService = archiveService;
        _stockService = stockService;
        _dictionaryService = dictionaryService;
        _exportService = exportService;
        _settingsService = settingsService;
        _windowService = windowService;
    }

    public int? EditingOrderId { get; private set; }

    public IWindowService WindowService => _windowService;

    public IRepairOrderArchiveService ArchiveService => _archiveService;

    public bool ShowActiveOrders => ActiveTab == RepairOrderListTab.Active;

    public bool ShowClosedOrders => ActiveTab == RepairOrderListTab.Closed;

    public bool ShowArchiveOrders => ActiveTab == RepairOrderListTab.Archive;

    public string CreatedSortGlyph => SortColumn == RepairOrderSortColumn.CreatedAt
        ? (SortDescending ? "↓" : "↑")
        : string.Empty;

    public string ClosedSortGlyph => SortColumn == RepairOrderSortColumn.ClosedAt
        ? (SortDescending ? "↓" : "↑")
        : string.Empty;

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    public bool HasDateFilter => DateFrom.HasValue || DateTo.HasValue;

    public bool IsEditable => OrderStatus == RepairOrderStatus.Active && !IsReadOnlyView;

    public bool HasOrderNotes => !string.IsNullOrWhiteSpace(OrderNotes);

    public bool ShowEditableNotes => IsEditable;

    public bool ShowReadOnlyNotes => !IsEditable && HasOrderNotes;

    public bool ShowNotesField => ShowEditableNotes || ShowReadOnlyNotes;

    public FluentSymbol NotesChevronSymbol => IsNotesExpanded ? FluentSymbol.ChevronUp : FluentSymbol.ChevronDown;

    public string NotesExpandTooltip => IsNotesExpanded
        ? "Згорнути поле нотатки"
        : "Розгорнути поле нотатки для багаторядкового введення";

    public bool HasClosedAt => !string.IsNullOrWhiteSpace(ClosedAtText);

    public bool IsClosed => OrderStatus == RepairOrderStatus.Closed;

    public bool CanSwitchToEditMode => OrderStatus == RepairOrderStatus.Active && IsReadOnlyView;

    public bool CanUnarchiveCurrentOrder => IsClosed && IsOrderArchived;

    public bool IsDraftState => IsEditable && (EditingOrderId is null || HasUnsavedChanges);

    public string HeaderTitle => $"Ремонтна відомість № {OrderNumber}";

    public string StatusBadgeText
    {
        get
        {
            if (IsClosed && IsOrderArchived)
            {
                return "Статус: Архів (Тільки перегляд)";
            }

            if (IsClosed)
            {
                return "Статус: Закрита (Тільки перегляд)";
            }

            if (IsReadOnlyView)
            {
                return "Статус: Активна (Тільки перегляд)";
            }

            if (EditingOrderId is null)
            {
                return "Статус: Чернетка (Не збережено)";
            }

            return HasUnsavedChanges
                ? "Статус: Чернетка (Незбережені зміни)"
                : "Статус: Активна";
        }
    }

    public ObservableCollection<RepairOrderListRowViewModel> Orders { get; } = [];

    public ObservableCollection<RepairOrderEditorLineViewModel> AllEditorLines { get; } = [];

    public ObservableCollection<RepairOrderEditorLineViewModel> FilteredEditorLines { get; } = [];

    public ObservableCollection<CategoryFilterOption> PickerCategories { get; } = [];

    public ObservableCollection<StockPickerMaterialViewModel> FilteredPickerMaterials { get; } = [];

    public event Action? EditorStateChanged;

    public async Task RefreshActiveViewAsync()
    {
        if (IsEditorOpen)
        {
            if (EditingOrderId.HasValue)
            {
                await OpenOrderAsync(EditingOrderId.Value, readOnly: IsReadOnlyView);
            }
            else
            {
                await LoadEditorLookupsAsync();
                RebuildFilteredPickerMaterials();
            }
        }
        else
        {
            await RefreshListAsync();
        }
    }

    #region Команди та методи списку

    public async Task RefreshListAsync()
    {
        IsLoading = true;
        try
        {
            var expandedIds = Orders.Where(o => o.IsExpanded).Select(o => o.Id).ToHashSet();

            var filter = new RepairOrderFilter(
                Status: ActiveTab == RepairOrderListTab.Active
                    ? RepairOrderStatus.Active
                    : RepairOrderStatus.Closed,
                DateFrom: DateFrom?.DateTime.Date,
                DateTo: DateTo?.DateTime.Date,
                SearchText: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
                IsArchived: ActiveTab == RepairOrderListTab.Archive);

            var list = await _repairOrderService.GetOrdersAsync(filter);

            IEnumerable<RepairOrderSummaryDto> sorted = SortColumn switch
            {
                RepairOrderSortColumn.ClosedAt => SortDescending
                    ? list.OrderByDescending(o => o.ClosedAt ?? DateTime.MinValue).ThenByDescending(o => o.Id)
                    : list.OrderBy(o => o.ClosedAt ?? DateTime.MaxValue).ThenBy(o => o.Id),
                _ => SortDescending
                    ? list.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
                    : list.OrderBy(o => o.CreatedAt).ThenBy(o => o.Id)
            };

            Orders.Clear();
            foreach (var dto in sorted)
            {
                var row = new RepairOrderListRowViewModel(dto);
                Orders.Add(row);

                if (expandedIds.Contains(dto.Id))
                {
                    await ToggleExpandRowAsync(row);
                }
            }

            IsListEmpty = Orders.Count == 0;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task ShowActiveAsync()
    {
        if (ActiveTab == RepairOrderListTab.Active)
        {
            return;
        }

        ActiveTab = RepairOrderListTab.Active;
        await RefreshListAsync();
    }

    [RelayCommand]
    private async Task ShowClosedAsync()
    {
        if (ActiveTab == RepairOrderListTab.Closed)
        {
            return;
        }

        ActiveTab = RepairOrderListTab.Closed;
        await RefreshListAsync();
    }

    [RelayCommand]
    private async Task ShowArchiveAsync()
    {
        if (ActiveTab == RepairOrderListTab.Archive)
        {
            return;
        }

        ActiveTab = RepairOrderListTab.Archive;
        await RefreshListAsync();
    }

    [RelayCommand]
    private async Task ToggleSortByCreatedAtAsync()
    {
        if (SortColumn == RepairOrderSortColumn.CreatedAt)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = RepairOrderSortColumn.CreatedAt;
            SortDescending = true;
        }

        await RefreshListAsync();
    }

    [RelayCommand]
    private async Task ToggleSortByClosedAtAsync()
    {
        if (SortColumn == RepairOrderSortColumn.ClosedAt)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = RepairOrderSortColumn.ClosedAt;
            SortDescending = true;
        }

        await RefreshListAsync();
    }

    [RelayCommand]
    private void ToggleNotesExpanded()
    {
        IsNotesExpanded = !IsNotesExpanded;
        EditorStateChanged?.Invoke();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }

    [RelayCommand]
    private async Task ClearDateFilterAsync()
    {
        _suppressListRefresh = true;
        try
        {
            DateFrom = null;
            DateTo = null;
        }
        finally
        {
            _suppressListRefresh = false;
        }

        await RefreshListAsync();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressListRefresh)
        {
            _ = RefreshListAsync();
        }
    }

    partial void OnDateFromChanged(DateTimeOffset? value)
    {
        if (!_suppressListRefresh)
        {
            _ = RefreshListAsync();
        }
    }

    partial void OnDateToChanged(DateTimeOffset? value)
    {
        if (!_suppressListRefresh)
        {
            _ = RefreshListAsync();
        }
    }

    public async Task ToggleExpandRowAsync(RepairOrderListRowViewModel row)
    {
        if (row.IsExpanded)
        {
            row.IsExpanded = false;
            return;
        }

        row.IsExpanded = true;
        if (row.ItemsLoaded)
        {
            return;
        }

        row.IsLoadingItems = true;
        try
        {
            var detail = await _repairOrderService.GetOrderByIdAsync(row.Id);
            row.PreviewItems.Clear();

            if (detail is not null)
            {
                foreach (var item in detail.Items)
                {
                    var formatted = StockMaterialRowViewModel.FormatQuantity(item.Quantity, item.UnitDecimalPlaces);
                    row.PreviewItems.Add(new RepairOrderPreviewItemViewModel(
                        item.MaterialName,
                        $"{formatted} {item.UnitShortName}"));
                }
            }

            row.ItemsLoaded = true;
        }
        finally
        {
            row.IsLoadingItems = false;
        }
    }

    public async Task DeleteOrderAsync(RepairOrderListRowViewModel row)
    {
        var result = await _repairOrderService.DeleteDraftAsync(row.Id);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Активну відомість № {row.OrderNumber} видалено.", InfoBarSeverity.Success);
        await RefreshListAsync();
    }

    public async Task UnarchiveOrderAsync(int orderId, string orderNumber)
    {
        var result = await _repairOrderService.UnarchiveOrderAsync(orderId);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        if (IsEditorOpen && EditingOrderId == orderId)
        {
            IsOrderArchived = false;
            EditorStateChanged?.Invoke();
        }
        else
        {
            await RefreshListAsync();
        }

        _windowService.ShowNotification(
            $"Відомість № {orderNumber} повернуто з архіву у вкладку «Закриті».",
            InfoBarSeverity.Success);
    }

    #endregion

    #region Відкриття редактора та завантаження довідників

    public async Task OpenNewOrderAsync()
    {
        IsLoading = true;
        _suppressDirtyTracking = true;
        try
        {
            await LoadEditorLookupsAsync();

            EditingOrderId = null;
            OrderNumber = await _repairOrderService.GenerateNextOrderNumberAsync();
            OrderStatus = RepairOrderStatus.Active;
            IsOrderArchived = false;
            IsReadOnlyView = false;
            HasUnsavedChanges = false;
            OrderNotes = string.Empty;
            IsNotesExpanded = false;
            CreatedAtText = DateTime.Now.ToString("dd.MM.yyyy", UkCulture);
            ClosedAtText = string.Empty;
            AssigneeText = string.Empty;
            EquipmentText = string.Empty;

            AllEditorLines.Clear();
            EditorItemSearchText = string.Empty;
            PickerSearchText = string.Empty;
            HasAnyShortage = false;
            ShortageSummaryBanner = string.Empty;

            SyncPickerInOrderFlags();
            RebuildFilteredEditorLines();
            RebuildFilteredPickerMaterials();

            IsEditorOpen = true;
            OnPropertyChanged(nameof(IsDraftState));
            OnPropertyChanged(nameof(StatusBadgeText));
            EditorStateChanged?.Invoke();
        }
        finally
        {
            _suppressDirtyTracking = false;
            IsLoading = false;
        }
    }

    public async Task OpenOrderAsync(int orderId, bool readOnly = false)
    {
        IsLoading = true;
        _suppressDirtyTracking = true;
        try
        {
            await LoadEditorLookupsAsync();

            var detail = await _repairOrderService.GetOrderByIdAsync(orderId);
            if (detail is null)
            {
                _windowService.ShowNotification("Ремонтну відомість не знайдено.", InfoBarSeverity.Error);
                return;
            }

            EditingOrderId = detail.Id;
            OrderNumber = detail.OrderNumber;
            OrderStatus = detail.Status;
            IsOrderArchived = detail.IsArchived;
            IsReadOnlyView = readOnly || detail.Status == RepairOrderStatus.Closed;
            HasUnsavedChanges = false;
            OrderNotes = detail.Description ?? string.Empty;
            IsNotesExpanded = ShouldAutoExpandNotes(OrderNotes);
            CreatedAtText = detail.CreatedAt.ToString("dd.MM.yyyy", UkCulture);
            ClosedAtText = detail.ClosedAt?.ToString("dd.MM.yyyy HH:mm", UkCulture) ?? string.Empty;

            AssigneeText = detail.AssigneeName ?? string.Empty;
            EquipmentText = detail.EquipmentName ?? string.Empty;

            var editable = detail.Status == RepairOrderStatus.Active && !IsReadOnlyView;

            AllEditorLines.Clear();
            foreach (var item in detail.Items)
            {
                var compatible = GetCompatibleUnitsFor(item.MaterialUnitId);
                var selectedUnit = compatible.FirstOrDefault(u => u.Id == item.UnitId)
                    ?? _unitsById.GetValueOrDefault(item.UnitId)
                    ?? compatible.First();

                AllEditorLines.Add(new RepairOrderEditorLineViewModel(
                    item.MaterialId,
                    item.MaterialName,
                    item.CategoryName,
                    item.MaterialUnitId,
                    item.MaterialUnitShortName,
                    item.AvailableInMaterialUnit,
                    selectedUnit,
                    compatible,
                    item.Quantity,
                    isEditable: editable));
            }

            EditorItemSearchText = string.Empty;
            SyncPickerInOrderFlags();
            RebuildFilteredEditorLines();
            RebuildFilteredPickerMaterials();

            if (editable)
            {
                await EvaluateLiveShortagesAsync();
            }
            else
            {
                ClearShortageIndicators();
            }

            IsEditorOpen = true;
            OnPropertyChanged(nameof(IsDraftState));
            OnPropertyChanged(nameof(StatusBadgeText));
            EditorStateChanged?.Invoke();
        }
        finally
        {
            _suppressDirtyTracking = false;
            IsLoading = false;
        }
    }

    public async Task SwitchToEditModeAsync()
    {
        if (OrderStatus != RepairOrderStatus.Active || !IsReadOnlyView)
        {
            return;
        }

        IsReadOnlyView = false;
        foreach (var line in AllEditorLines)
        {
            line.IsEditable = true;
        }

        await EvaluateLiveShortagesAsync();
        EditorStateChanged?.Invoke();
    }

    public async Task CloseEditorAndReturnAsync()
    {
        IsEditorOpen = false;
        HasUnsavedChanges = false;
        IsReadOnlyView = false;
        EditorStateChanged?.Invoke();
        await RefreshListAsync();
    }

    public void ForceCloseEditorIfOpen()
    {
        if (!IsEditorOpen)
        {
            return;
        }

        IsEditorOpen = false;
        EditingOrderId = null;
        HasUnsavedChanges = false;
        IsReadOnlyView = false;
        EditorStateChanged?.Invoke();
    }

    [RelayCommand]
    private async Task BackToListAsync() => await CloseEditorAndReturnAsync();

    private async Task LoadEditorLookupsAsync()
    {
        _allUnits = await _dictionaryService.GetUnitsAsync();
        _unitsById = _allUnits.ToDictionary(u => u.Id);
        _compatibleUnitsByRoot = _allUnits
            .GroupBy(u => u.RootUnitId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<MeasurementUnitDto>)g
                    .OrderBy(u => u.BaseUnitId.HasValue ? 1 : 0)
                    .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList());

        await RefreshLookupNamesAsync();

        var currentCatId = SelectedPickerCategory?.CategoryId;

        var wasSuppressingDirty = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        _suppressPickerFilter = true;
        try
        {
            var categories = await _dictionaryService.GetCategoriesAsync();
            SelectedPickerCategory = null;
            PickerCategories.Clear();
            var allCat = new CategoryFilterOption(null, "Усі категорії", null, HasColorDot: false);
            PickerCategories.Add(allCat);
            foreach (var c in categories)
            {
                PickerCategories.Add(new CategoryFilterOption(c.Id, c.Name, c.ColorHex, HasColorDot: true));
            }

            SelectedPickerCategory = PickerCategories.FirstOrDefault(c => c.CategoryId == currentCatId) ?? allCat;
        }
        finally
        {
            _suppressPickerFilter = false;
            _suppressDirtyTracking = wasSuppressingDirty;
        }

        var stockMaterials = await _stockService.GetMaterialsAsync();
        var inOrderIds = AllEditorLines.Select(l => l.MaterialId).ToHashSet();

        _allPickerMaterials = stockMaterials
            .Select(m => new StockPickerMaterialViewModel(
                m.Id,
                m.Name,
                m.CategoryId,
                m.CategoryName,
                m.UnitId,
                m.UnitShortName,
                m.UnitDecimalPlaces,
                m.Quantity,
                inOrderIds.Contains(m.Id)))
            .ToList();
    }

    public IReadOnlyList<string> GetAssigneeSuggestions(string? query)
    {
        var trimmed = query?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return _allAssigneeNames;
        }

        return _allAssigneeNames
            .Where(name => name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public IReadOnlyList<string> GetEquipmentSuggestions(string? query)
    {
        var trimmed = query?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return _allEquipmentNames;
        }

        return _allEquipmentNames
            .Where(name => name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private async Task RefreshLookupNamesAsync()
    {
        var assignees = await _dictionaryService.GetAssigneesAsync();
        _allAssigneeNames = assignees.Select(a => a.Name).ToList();

        var equipment = await _dictionaryService.GetEquipmentAsync();
        _allEquipmentNames = equipment.Select(e => e.Name).ToList();
    }

    private IReadOnlyList<MeasurementUnitDto> GetCompatibleUnitsFor(int materialUnitId)
    {
        if (_unitsById.TryGetValue(materialUnitId, out var unit)
            && _compatibleUnitsByRoot.TryGetValue(unit.RootUnitId, out var list))
        {
            return list;
        }

        return _allUnits.Take(1).ToList();
    }

    #endregion

    #region Позиції редактора та підбір зі складу

    partial void OnAssigneeTextChanged(string value) => MarkDirty();

    partial void OnEquipmentTextChanged(string value) => MarkDirty();

    partial void OnOrderNotesChanged(string value) => MarkDirty();

    partial void OnEditorItemSearchTextChanged(string value) => RebuildFilteredEditorLines();

    private void MarkDirty()
    {
        if (_suppressDirtyTracking || !IsEditorOpen || !IsEditable)
        {
            return;
        }

        if (!HasUnsavedChanges)
        {
            HasUnsavedChanges = true;
            EditorStateChanged?.Invoke();
        }
    }

    partial void OnPickerSearchTextChanged(string value)
    {
        if (!_suppressPickerFilter)
        {
            RebuildFilteredPickerMaterials();
        }
    }

    partial void OnSelectedPickerCategoryChanged(CategoryFilterOption? value)
    {
        if (!_suppressPickerFilter)
        {
            RebuildFilteredPickerMaterials();
        }
    }

    public async Task AddMaterialToOrderAsync(StockPickerMaterialViewModel pickerItem)
    {
        if (!IsEditable || pickerItem.IsAlreadyInOrder)
        {
            return;
        }

        var compatible = GetCompatibleUnitsFor(pickerItem.UnitId);
        var defaultUnit = compatible.FirstOrDefault(u => u.Id == pickerItem.UnitId) ?? compatible.First();

        var line = new RepairOrderEditorLineViewModel(
            pickerItem.MaterialId,
            pickerItem.Name,
            pickerItem.CategoryName,
            pickerItem.UnitId,
            pickerItem.UnitShortName,
            pickerItem.Quantity,
            defaultUnit,
            compatible,
            quantity: 1m,
            isEditable: true);

        AllEditorLines.Add(line);
        pickerItem.IsAlreadyInOrder = true;
        MarkDirty();

        RebuildFilteredEditorLines();
        await EvaluateLiveShortagesAsync();
    }

    public async Task RemoveOrderLineAsync(RepairOrderEditorLineViewModel line)
    {
        if (!IsEditable)
        {
            return;
        }

        AllEditorLines.Remove(line);
        MarkDirty();
        SyncPickerInOrderFlags();
        RebuildFilteredEditorLines();
        await EvaluateLiveShortagesAsync();
    }

    public async Task IncrementLineAsync(RepairOrderEditorLineViewModel line)
    {
        if (!IsEditable)
        {
            return;
        }

        line.Quantity = Math.Round(line.Quantity + 1m, line.UnitDecimalPlaces, MidpointRounding.AwayFromZero);
        MarkDirty();
        await EvaluateLiveShortagesAsync();
    }

    public async Task DecrementLineAsync(RepairOrderEditorLineViewModel line)
    {
        if (!IsEditable)
        {
            return;
        }

        var minValue = line.UnitDecimalPlaces == 0 ? 1m : 0.01m;
        var next = Math.Max(minValue, line.Quantity - 1m);
        line.Quantity = Math.Round(next, line.UnitDecimalPlaces, MidpointRounding.AwayFromZero);
        MarkDirty();
        await EvaluateLiveShortagesAsync();
    }

    public async Task<string> CommitLineQuantityAsync(RepairOrderEditorLineViewModel line, string rawText)
    {
        if (!IsEditable)
        {
            return line.QuantityText;
        }

        if (!StockViewModel.TryParseDecimal(rawText, out var parsed) || parsed <= 0m)
        {
            _windowService.ShowNotification("Кількість має бути більшою за нуль.", InfoBarSeverity.Warning);
            return line.QuantityText;
        }

        var rounded = Math.Round(parsed, line.UnitDecimalPlaces, MidpointRounding.AwayFromZero);
        if (rounded <= 0m)
        {
            _windowService.ShowNotification("Кількість має бути більшою за нуль.", InfoBarSeverity.Warning);
            return line.QuantityText;
        }

        line.Quantity = rounded;
        MarkDirty();
        await EvaluateLiveShortagesAsync();
        return line.QuantityText;
    }

    public async Task ChangeLineUnitAsync(RepairOrderEditorLineViewModel line, MeasurementUnitDto newUnit)
    {
        if (!IsEditable || newUnit.Id == line.UnitId)
        {
            return;
        }

        line.SelectedUnit = newUnit;
        var rounded = Math.Round(line.Quantity, newUnit.DecimalPlaces, MidpointRounding.AwayFromZero);
        if (rounded <= 0m)
        {
            rounded = 1m;
        }

        line.Quantity = rounded;
        MarkDirty();
        await EvaluateLiveShortagesAsync();
    }

    private async Task EvaluateLiveShortagesAsync()
    {
        if (!IsEditable || AllEditorLines.Count == 0)
        {
            ClearShortageIndicators();
            return;
        }

        var itemRequests = AllEditorLines
            .Select(l => new RepairOrderItemRequest(l.MaterialId, l.UnitId, l.Quantity))
            .ToList();

        var check = await _repairOrderService.CheckShortagesAsync(itemRequests);
        if (check.IsFailure)
        {
            ClearShortageIndicators();
            return;
        }

        var shortageByMaterial = check.Value.Shortages.ToDictionary(s => s.MaterialId);

        foreach (var line in AllEditorLines)
        {
            if (shortageByMaterial.TryGetValue(line.MaterialId, out var s))
            {
                line.HasShortage = true;
                line.ShortageText =
                    $"Нестача: потрібно {s.RequiredQuantity.ToString("0.####", UkCulture)} {s.UnitShortName}, " +
                    $"на складі {s.AvailableQuantity.ToString("0.####", UkCulture)} {s.UnitShortName}";
            }
            else
            {
                line.HasShortage = false;
                line.ShortageText = string.Empty;
            }
        }

        HasAnyShortage = shortageByMaterial.Count > 0;
        ShortageSummaryBanner = HasAnyShortage
            ? $"Виявлено нестачу на складі по {shortageByMaterial.Count} позиціях. Скоригуйте кількість або поповніть склад перед закриттям."
            : string.Empty;
    }

    private void ClearShortageIndicators()
    {
        foreach (var line in AllEditorLines)
        {
            line.HasShortage = false;
            line.ShortageText = string.Empty;
        }

        HasAnyShortage = false;
        ShortageSummaryBanner = string.Empty;
    }

    private void SyncPickerInOrderFlags()
    {
        var inOrderIds = AllEditorLines.Select(l => l.MaterialId).ToHashSet();
        foreach (var item in _allPickerMaterials)
        {
            item.IsAlreadyInOrder = inOrderIds.Contains(item.MaterialId);
        }
    }

    private void RebuildFilteredEditorLines()
    {
        var search = EditorItemSearchText?.Trim();
        FilteredEditorLines.Clear();

        foreach (var line in AllEditorLines)
        {
            if (string.IsNullOrWhiteSpace(search)
                || line.MaterialName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || line.CategoryName.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                FilteredEditorLines.Add(line);
            }
        }

        IsEditorLinesEmpty = FilteredEditorLines.Count == 0;
    }

    private void RebuildFilteredPickerMaterials()
    {
        var search = PickerSearchText?.Trim();
        var catId = SelectedPickerCategory?.CategoryId;

        FilteredPickerMaterials.Clear();
        foreach (var item in _allPickerMaterials)
        {
            if (catId.HasValue && item.CategoryId != catId.Value)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(search)
                && !item.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !item.CategoryName.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredPickerMaterials.Add(item);
        }

        IsPickerEmpty = FilteredPickerMaterials.Count == 0;
    }

    #endregion

    #region Збереження, закриття, експорт і друк

    public async Task<Result<RepairOrderDetailDto>> SaveDraftAsync(bool showSuccessToast = true)
    {
        if (!IsEditable)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.OrderAlreadyClosed("Відомість вже закрита."));
        }

        var request = new SaveRepairOrderRequest(
            OrderNumber,
            AssigneeId: null,
            EquipmentId: null,
            Description: string.IsNullOrWhiteSpace(OrderNotes) ? null : OrderNotes.Trim(),
            AllEditorLines.Select(l => new RepairOrderItemRequest(l.MaterialId, l.UnitId, l.Quantity)).ToList(),
            AssigneeName: AssigneeText,
            EquipmentName: EquipmentText);

        var result = EditingOrderId.HasValue
            ? await _repairOrderService.UpdateDraftAsync(EditingOrderId.Value, request)
            : await _repairOrderService.CreateDraftAsync(request);

        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return result;
        }

        var wasSuppressingDirty = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        try
        {
            EditingOrderId = result.Value.Id;
            OrderNumber = result.Value.OrderNumber;
            OrderStatus = result.Value.Status;
            AssigneeText = result.Value.AssigneeName ?? string.Empty;
            EquipmentText = result.Value.EquipmentName ?? string.Empty;
            HasUnsavedChanges = false;
            CreatedAtText = result.Value.CreatedAt.ToString("dd.MM.yyyy", UkCulture);
        }
        finally
        {
            _suppressDirtyTracking = wasSuppressingDirty;
        }

        await RefreshLookupNamesAsync();

        OnPropertyChanged(nameof(IsDraftState));
        OnPropertyChanged(nameof(StatusBadgeText));
        EditorStateChanged?.Invoke();

        if (showSuccessToast)
        {
            _windowService.ShowNotification($"Відомість № {OrderNumber} збережено (статус: Активна).", InfoBarSeverity.Success);
        }

        return result;
    }

    public async Task<Result<RepairOrderDetailDto>> CloseAndPostAsync(PostCloseAction postAction)
    {
        if (!IsEditable)
        {
            return Result<RepairOrderDetailDto>.Fail(Error.OrderAlreadyClosed("Відомість вже закрита."));
        }

        var saveResult = await SaveDraftAsync(showSuccessToast: false);
        if (saveResult.IsFailure)
        {
            return saveResult;
        }

        var closeResult = await _repairOrderService.CloseOrderAsync(EditingOrderId!.Value);
        if (closeResult.IsFailure)
        {
            if (closeResult.Error!.Code != ErrorCode.InsufficientStock)
            {
                _windowService.ShowNotification(closeResult.Error.Message, InfoBarSeverity.Error);
            }

            await EvaluateLiveShortagesAsync();
            return closeResult;
        }

        OrderStatus = RepairOrderStatus.Closed;
        IsOrderArchived = false;
        IsReadOnlyView = true;
        HasUnsavedChanges = false;
        ClosedAtText = closeResult.Value.ClosedAt?.ToString("dd.MM.yyyy HH:mm", UkCulture) ?? string.Empty;
        foreach (var line in AllEditorLines)
        {
            line.IsEditable = false;
        }

        ClearShortageIndicators();
        EditorStateChanged?.Invoke();

        _windowService.ShowNotification(
            $"Відомість № {OrderNumber} успішно проведено та закрито. Матеріали списано зі складу.",
            InfoBarSeverity.Success);

        switch (postAction)
        {
            case PostCloseAction.ExportPdf:
                await ExportSavedOrderPdfAsync(EditingOrderId.Value, OrderNumber);
                break;

            case PostCloseAction.ExportExcel:
                await ExportSavedOrderExcelAsync(EditingOrderId.Value, OrderNumber);
                break;

            case PostCloseAction.Print:
                await PrintSavedOrderAsync(EditingOrderId.Value, OrderNumber);
                break;
        }

        return closeResult;
    }

    public async Task ExportCurrentOrderPdfAsync()
    {
        var orderId = await EnsureOrderPersistedForExportAsync();
        if (orderId is null)
        {
            return;
        }

        await ExportSavedOrderPdfAsync(orderId.Value, OrderNumber);
    }

    public async Task ExportCurrentOrderExcelAsync()
    {
        var orderId = await EnsureOrderPersistedForExportAsync();
        if (orderId is null)
        {
            return;
        }

        await ExportSavedOrderExcelAsync(orderId.Value, OrderNumber);
    }

    public async Task PrintCurrentOrderAsync()
    {
        var orderId = await EnsureOrderPersistedForExportAsync();
        if (orderId is null)
        {
            return;
        }

        await PrintSavedOrderAsync(orderId.Value, OrderNumber);
    }

    private static bool ShouldAutoExpandNotes(string? notes)
        => !string.IsNullOrEmpty(notes)
           && (notes.Contains('\n') || notes.Contains('\r') || notes.Length > 85);

    private async Task<int?> EnsureOrderPersistedForExportAsync()
    {
        if (IsEditable)
        {
            var saved = await SaveDraftAsync(showSuccessToast: false);
            if (saved.IsFailure)
            {
                return null;
            }
        }

        return EditingOrderId;
    }

    private async Task ExportSavedOrderPdfAsync(int orderId, string orderNumber)
    {
        var safeNumber = orderNumber.Replace('/', '_').Replace('\\', '_');
        var path = await _windowService.ResolveExportSavePathAsync(
            $"Відомість_{safeNumber}",
            "PDF документ",
            ".pdf",
            _settingsService.Current.DefaultExportDirectory);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var result = await _exportService.ExportRepairOrderPdfAsync(orderId, path);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Відомість збережено у PDF: {path}", InfoBarSeverity.Success);
        if (_settingsService.Current.AutoOpenExportedFiles)
        {
            _windowService.OpenPathInShell(path);
        }
    }

    private async Task ExportSavedOrderExcelAsync(int orderId, string orderNumber)
    {
        var safeNumber = orderNumber.Replace('/', '_').Replace('\\', '_');
        var path = await _windowService.ResolveExportSavePathAsync(
            $"Відомість_{safeNumber}",
            "Таблиця Excel",
            ".xlsx",
            _settingsService.Current.DefaultExportDirectory);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var result = await _exportService.ExportRepairOrderExcelAsync(orderId, path);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Відомість збережено в Excel: {path}", InfoBarSeverity.Success);
        if (_settingsService.Current.AutoOpenExportedFiles)
        {
            _windowService.OpenPathInShell(path);
        }
    }

    private async Task PrintSavedOrderAsync(int orderId, string orderNumber)
    {
        var pdfResult = await _exportService.ExportRepairOrderPdfAsync(orderId);
        if (pdfResult.IsFailure)
        {
            _windowService.ShowNotification(pdfResult.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        var printed = await _windowService.PrintPdfBytesAsync(pdfResult.Value, $"Відомість_{orderNumber}");
        if (printed)
        {
            _windowService.ShowNotification($"Відомість № {orderNumber} надіслано на друк.", InfoBarSeverity.Informational);
        }
    }

    #endregion
}

