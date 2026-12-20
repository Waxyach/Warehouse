using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.RepairOrders;
using Warehouse.Core.Domain.Enums;
using Windows.UI;

namespace Warehouse.ViewModels;

public sealed record SelectableEntityOption(int? Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record RepairOrderPreviewItemViewModel(
    string MaterialName,
    string FormattedQuantity);

public sealed partial class RepairOrderListRowViewModel : ObservableObject
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronSymbol))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsLoadingItems { get; set; }

    public RepairOrderListRowViewModel(RepairOrderSummaryDto dto)
    {
        Id = dto.Id;
        OrderNumber = dto.OrderNumber;
        Status = dto.Status;
        IsArchived = dto.IsArchived;
        StatusLabel = dto.StatusLabel;
        AssigneeName = string.IsNullOrWhiteSpace(dto.AssigneeName) ? "—" : dto.AssigneeName;
        EquipmentName = string.IsNullOrWhiteSpace(dto.EquipmentName) ? "—" : dto.EquipmentName;
        CreatedAt = dto.CreatedAt;
        ClosedAt = dto.ClosedAt;
        CreatedAtText = dto.CreatedAt.ToString("dd.MM.yyyy", UkCulture);
        ClosedAtText = dto.ClosedAt?.ToString("dd.MM.yyyy HH:mm", UkCulture) ?? "—";
        ItemCount = dto.ItemCount;
        Notes = dto.Description?.Trim() ?? string.Empty;
    }

    public int Id { get; }

    public string OrderNumber { get; }

    public RepairOrderStatus Status { get; }

    public bool IsArchived { get; }

    public string StatusLabel { get; }

    public string AssigneeName { get; }

    public string EquipmentName { get; }

    public DateTime CreatedAt { get; }

    public DateTime? ClosedAt { get; }

    public string CreatedAtText { get; }

    public string ClosedAtText { get; }

    public int ItemCount { get; }

    public string Notes { get; }

    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    public string NotesTooltip => $"Нотатка: {Notes}";

    public bool IsActive => Status == RepairOrderStatus.Active;

    public bool IsClosed => Status == RepairOrderStatus.Closed;

    public bool IsClosedNonArchived => Status == RepairOrderStatus.Closed && !IsArchived;

    public bool ShowEditAndDeleteButtons => !IsArchived;

    public bool ItemsLoaded { get; set; }

    public Symbol ChevronSymbol => IsExpanded ? Symbol.ChevronDown : Symbol.ChevronRight;

    public string PreviewHeaderLeft => $"Перелік матеріалів у відомості ({ItemCount} поз.):";

    public string PreviewHeaderRight => IsClosed
        ? $"Списано позицій: {ItemCount}"
        : $"Позицій до списання: {ItemCount}";

    public string EditTooltip => IsActive
        ? "Редагувати відомість"
        : "Закриту відомість не можна редагувати";

    public string DeleteTooltip => IsActive
        ? "Видалити активну відомість"
        : "Закриту відомість не можна видалити";

    public ObservableCollection<RepairOrderPreviewItemViewModel> PreviewItems { get; } = [];
}

public sealed partial class RepairOrderEditorLineViewModel : ObservableObject
{
    private SolidColorBrush? _normalBg;
    private SolidColorBrush? _shortageBg;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuantityText))]
    [NotifyPropertyChangedFor(nameof(CanDecrement))]
    public partial decimal Quantity { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnitId))]
    [NotifyPropertyChangedFor(nameof(UnitShortName))]
    [NotifyPropertyChangedFor(nameof(UnitDecimalPlaces))]
    [NotifyPropertyChangedFor(nameof(QuantityText))]
    [NotifyPropertyChangedFor(nameof(CanDecrement))]
    public partial MeasurementUnitDto SelectedUnit { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowBackgroundBrush))]
    public partial bool HasShortage { get; set; }

    [ObservableProperty]
    public partial string ShortageText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEditable { get; set; }

    public RepairOrderEditorLineViewModel(
        int materialId,
        string materialName,
        string categoryName,
        int materialUnitId,
        string materialUnitShortName,
        decimal availableInMaterialUnit,
        MeasurementUnitDto selectedUnit,
        IReadOnlyList<MeasurementUnitDto> compatibleUnits,
        decimal quantity,
        bool isEditable)
    {
        MaterialId = materialId;
        MaterialName = materialName;
        CategoryName = categoryName;
        MaterialUnitId = materialUnitId;
        MaterialUnitShortName = materialUnitShortName;
        AvailableInMaterialUnit = availableInMaterialUnit;
        CompatibleUnits = compatibleUnits;
        SelectedUnit = selectedUnit;
        Quantity = quantity;
        IsEditable = isEditable;
    }

    public int MaterialId { get; }

    public string MaterialName { get; }

    public string CategoryName { get; }

    public int MaterialUnitId { get; }

    public string MaterialUnitShortName { get; }

    public decimal AvailableInMaterialUnit { get; }

    public IReadOnlyList<MeasurementUnitDto> CompatibleUnits { get; }

    public int UnitId => SelectedUnit.Id;

    public string UnitShortName => SelectedUnit.ShortName;

    public int UnitDecimalPlaces => SelectedUnit.DecimalPlaces;

    public bool CanSwitchUnit => IsEditable && CompatibleUnits.Count > 1;

    public bool CanDecrement => IsEditable && Quantity > (UnitDecimalPlaces == 0 ? 1m : 0.01m);

    public string QuantityText => StockMaterialRowViewModel.FormatQuantity(Quantity, UnitDecimalPlaces);

    public SolidColorBrush RowBackgroundBrush => HasShortage
        ? (_shortageBg ??= new SolidColorBrush(Color.FromArgb(255, 254, 242, 242)))
        : (_normalBg ??= new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)));

    partial void OnIsEditableChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSwitchUnit));
        OnPropertyChanged(nameof(CanDecrement));
    }
}

public sealed partial class StockPickerMaterialViewModel : ObservableObject
{
    [ObservableProperty]
    public partial bool IsAlreadyInOrder { get; set; }

    public StockPickerMaterialViewModel(
        int materialId,
        string name,
        int categoryId,
        string categoryName,
        int unitId,
        string unitShortName,
        int unitDecimalPlaces,
        decimal quantity,
        bool isAlreadyInOrder)
    {
        MaterialId = materialId;
        Name = name;
        CategoryId = categoryId;
        CategoryName = categoryName;
        UnitId = unitId;
        UnitShortName = unitShortName;
        UnitDecimalPlaces = unitDecimalPlaces;
        Quantity = quantity;
        IsAlreadyInOrder = isAlreadyInOrder;

        var formattedQty = StockMaterialRowViewModel.FormatQuantity(quantity, unitDecimalPlaces);
        SubtitleText = $"{categoryName} • Залишок: {formattedQty} {unitShortName}";
    }

    public int MaterialId { get; }

    public string Name { get; }

    public int CategoryId { get; }

    public string CategoryName { get; }

    public int UnitId { get; }

    public string UnitShortName { get; }

    public int UnitDecimalPlaces { get; }

    public decimal Quantity { get; }

    public string SubtitleText { get; }
}

