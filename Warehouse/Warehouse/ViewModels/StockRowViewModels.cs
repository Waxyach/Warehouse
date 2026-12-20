using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Helpers;

namespace Warehouse.ViewModels;

public sealed record CategoryFilterOption(
    int? CategoryId,
    string Name,
    string? ColorHex,
    bool HasColorDot)
{
    private SolidColorBrush? _dotBrush;

    public SolidColorBrush DotBrush => _dotBrush ??= HasColorDot
        ? CategoryColorHelper.CreateSolidBrush(ColorHex)
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    public Visibility DotVisibility { get; } = HasColorDot ? Visibility.Visible : Visibility.Collapsed;

    public override string ToString() => Name;
}

public abstract partial class StockRowViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isDragOver;
}

public sealed partial class StockCategoryRowViewModel : StockRowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronSymbol))]
    private bool _isExpanded = true;

    public StockCategoryRowViewModel(
        int categoryId,
        string name,
        string colorHex,
        int sortOrder,
        bool isExpanded,
        List<StockMaterialRowViewModel> children)
    {
        CategoryId = categoryId;
        Name = name;
        ColorHex = colorHex;
        SortOrder = sortOrder;
        _isExpanded = isExpanded;
        Children = children;
        SummaryText = BuildSummaryText(children);
    }

    public StockCategoryRowViewModel(
        int categoryId,
        string name,
        string colorHex,
        int sortOrder,
        bool isExpanded,
        List<StockMaterialRowViewModel> children,
        SolidColorBrush? headerBackgroundBrush,
        SolidColorBrush? dotBrush)
        : this(categoryId, name, colorHex, sortOrder, isExpanded, children)
    {
        _headerBackgroundBrush = headerBackgroundBrush;
        _dotBrush = dotBrush;
    }

    private SolidColorBrush? _headerBackgroundBrush;
    private SolidColorBrush? _dotBrush;

    public int CategoryId { get; }

    public string Name { get; }

    public string ColorHex { get; }

    public int SortOrder { get; }

    public List<StockMaterialRowViewModel> Children { get; }

    public int ItemCount => Children.Count;

    public string ItemCountBadgeText => $"{ItemCount} поз.";

    public string SummaryText { get; private set; }

    public SolidColorBrush HeaderBackgroundBrush => _headerBackgroundBrush ??= CategoryColorHelper.CreateCategoryHeaderBrush(ColorHex);

    public SolidColorBrush DotBrush => _dotBrush ??= CategoryColorHelper.CreateSolidBrush(ColorHex);

    public Symbol ChevronSymbol => IsExpanded ? Symbol.ChevronDown : Symbol.ChevronRight;

    public void RefreshSummary()
    {
        SummaryText = BuildSummaryText(Children);
        OnPropertyChanged(nameof(SummaryText));
    }

    private static string BuildSummaryText(IReadOnlyList<StockMaterialRowViewModel> items)
    {
        if (items.Count == 0)
        {
            return string.Empty;
        }

        var distinctUnits = items.Select(i => i.UnitShortName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinctUnits.Count != 1)
        {
            return string.Empty;
        }

        var total = items.Sum(i => i.Quantity);
        var maxDecimals = items.Max(i => i.UnitDecimalPlaces);
        var uk = CultureInfo.GetCultureInfo("uk-UA");
        var formatted = maxDecimals <= 0
            ? total.ToString("0", uk)
            : total.ToString($"0.{new string('#', maxDecimals)}", uk);

        return $"Всього: {formatted} {distinctUnits[0]}";
    }
}

public sealed partial class StockMaterialRowViewModel : StockRowViewModel
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowBackgroundBrush))]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuantityText))]
    [NotifyPropertyChangedFor(nameof(CanDecrement))]
    [NotifyPropertyChangedFor(nameof(CanRevertRow))]
    private decimal _quantity;

    [ObservableProperty]
    private MeasurementUnitDto? _selectedUnit;

    public StockMaterialRowViewModel(
        int materialId,
        string name,
        int categoryId,
        string? categoryColorHex,
        int unitId,
        string unitShortName,
        int unitDecimalPlaces,
        decimal quantity,
        decimal sessionInitialQuantity,
        bool canDelete,
        IReadOnlyList<MeasurementUnitDto> compatibleUnits,
        Action<StockMaterialRowViewModel>? selectionChangedCallback)
    {
        MaterialId = materialId;
        Name = name;
        CategoryId = categoryId;
        CategoryColorHex = categoryColorHex;
        UnitId = unitId;
        UnitShortName = unitShortName;
        UnitDecimalPlaces = unitDecimalPlaces;
        _quantity = quantity;
        SessionInitialQuantity = sessionInitialQuantity;
        CanDelete = canDelete;
        CompatibleUnits = compatibleUnits;
        _selectedUnit = compatibleUnits.FirstOrDefault(u => u.Id == unitId) ?? compatibleUnits.FirstOrDefault();
        _selectionChangedCallback = selectionChangedCallback;
    }

    private SolidColorBrush? _selectedRowBg;
    private SolidColorBrush? _baseRowBackgroundBrush;
    private readonly Action<StockMaterialRowViewModel>? _selectionChangedCallback;

    public bool IsUpdatingFromBinding { get; set; }

    public int MaterialId { get; }

    public string Name { get; }

    public int CategoryId { get; }

    public string CategoryColorHex { get; }

    public int UnitId { get; }

    public string UnitShortName { get; }

    public int UnitDecimalPlaces { get; }

    public decimal SessionInitialQuantity { get; }

    public bool CanDelete { get; }

    public string DeleteTooltip => CanDelete
        ? "Видалити матеріал"
        : "Неможливо видалити: матеріал використовується у ремонтних відомостях";

    public bool CanSwitchUnit => CompatibleUnits.Count > 1;

    public bool CanDecrement => Quantity > 0m;

    public bool CanRevertRow => Quantity != SessionInitialQuantity;

    public string QuantityText => FormatQuantity(Quantity, UnitDecimalPlaces);

    public IReadOnlyList<MeasurementUnitDto> CompatibleUnits { get; }

    public SolidColorBrush RowBackgroundBrush => IsSelected
        ? (_selectedRowBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(255, 219, 234, 254)))
        : (_baseRowBackgroundBrush ??= CategoryColorHelper.CreateMaterialRowBrush(CategoryColorHex));

    partial void OnIsSelectedChanged(bool value)
    {
        if (IsUpdatingFromBinding)
        {
            return;
        }

        _selectionChangedCallback?.Invoke(this);
    }

    public static string FormatQuantity(decimal value, int decimalPlaces)
    {
        var format = decimalPlaces <= 0 ? "0" : $"0.{new string('0', decimalPlaces)}";
        return value.ToString(format, UkCulture);
    }
}

