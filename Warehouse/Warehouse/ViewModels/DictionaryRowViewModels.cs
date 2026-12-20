using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Helpers;

namespace Warehouse.ViewModels;

public enum DictionarySubTab
{
    Categories = 0,
    Units = 1,
    Equipment = 2,
    Assignees = 3
}

public sealed record DecimalPlacesOption(int Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record BaseUnitOption(int? UnitId, string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

public sealed partial class DictionaryCategoryRowViewModel : ObservableObject
{
    [ObservableProperty]
    public partial bool IsDragOver { get; set; }

    public DictionaryCategoryRowViewModel(
        CategoryDto dto,
        int displayPriority,
        bool canMoveUp,
        bool canMoveDown)
    {
        Dto = dto;
        DisplayPriority = displayPriority;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
    }

    private SolidColorBrush? _colorBrush;

    public CategoryDto Dto { get; }

    public int Id => Dto.Id;

    public string Name => Dto.Name;

    public string ColorHex => Dto.ColorHex;

    public int DisplayPriority { get; }

    public SolidColorBrush ColorBrush => _colorBrush ??= CategoryColorHelper.CreateSolidBrush(Dto.ColorHex);

    public bool CanMoveUp { get; }

    public bool CanMoveDown { get; }

    public bool CanDelete => Dto.CanDelete;

    public string DeleteTooltip => CanDelete
        ? "Видалити категорію"
        : $"Неможливо видалити: до категорії прив'язано {Dto.MaterialCount} матеріалів";
}

public sealed class DictionaryUnitRowViewModel
{
    public DictionaryUnitRowViewModel(MeasurementUnitDto dto)
    {
        Dto = dto;
        IsBaseUnit = !dto.BaseUnitId.HasValue;
        BaseUnitDisplay = IsBaseUnit
            ? "— (базова)"
            : $"{dto.BaseUnitShortName} ({dto.BaseUnitName})";

        FactorDisplay = dto.FactorToBase.ToString("0.####", CultureInfo.InvariantCulture);
        PrecisionLabel = FormatPrecisionLabel(dto.DecimalPlaces);
    }

    public MeasurementUnitDto Dto { get; }

    public int Id => Dto.Id;

    public string ShortName => Dto.ShortName;

    public string Name => Dto.Name;

    public bool IsBaseUnit { get; }

    public string BaseUnitDisplay { get; }

    public string FactorDisplay { get; }

    public string PrecisionLabel { get; }

    public bool CanDelete => Dto.CanDelete;

    public string DeleteTooltip => CanDelete
        ? "Видалити одиницю вимірювання"
        : "Неможливо видалити: одиниця використовується в матеріалах, відомостях або є базовою для інших одиниць";

    public static string FormatPrecisionLabel(int decimalPlaces) => decimalPlaces switch
    {
        0 => "0 (цілочисельна)",
        1 => "1 знак (дробова)",
        2 => "2 знаки (дробова)",
        3 => "3 знаки (дробова)",
        4 => "4 знаки (дробова)",
        _ => $"{decimalPlaces} знаків"
    };

    public static List<DecimalPlacesOption> CreateDecimalPlacesOptions() =>
    [
        new DecimalPlacesOption(0, "0 (цілочисельна)"),
        new DecimalPlacesOption(1, "1 знак (дробова)"),
        new DecimalPlacesOption(2, "2 знаки (дробова)"),
        new DecimalPlacesOption(3, "3 знаки (дробова)"),
        new DecimalPlacesOption(4, "4 знаки (дробова)")
    ];
}

public sealed partial class DictionarySimpleItemRowViewModel : ObservableObject
{
    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditName { get; set; } = string.Empty;

    public DictionarySimpleItemRowViewModel(
        int id,
        string name,
        string? notes,
        int repairOrderCount,
        bool canDelete,
        string entityGenitiveLabel)
    {
        Id = id;
        Name = name;
        Notes = notes;
        RepairOrderCount = repairOrderCount;
        CanDelete = canDelete;
        EditName = name;
        DeleteTooltip = canDelete
            ? $"Видалити {entityGenitiveLabel}"
            : $"Неможливо видалити: використовується у {repairOrderCount} ремонтних відомостях";
    }

    public int Id { get; }

    public string Name { get; }

    public string? Notes { get; }

    public int RepairOrderCount { get; }

    public bool CanDelete { get; }

    public string DeleteTooltip { get; }

    public void BeginEdit()
    {
        EditName = Name;
        IsEditing = true;
    }

    public void CancelEdit()
    {
        EditName = Name;
        IsEditing = false;
    }
}

