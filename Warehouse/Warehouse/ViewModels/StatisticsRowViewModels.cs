using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentIcons.Common;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Contracts.Analytics;
using Warehouse.Helpers;
using Windows.UI;

namespace Warehouse.ViewModels;

public enum StatisticsPreset
{
    Week = 0,
    Month = 1,
    Quarter = 2,
    Custom = 3
}

public enum StatisticsDimensionTab
{
    Equipment = 0,
    Category = 1,
    Assignee = 2
}

public enum StatisticsSortColumn
{
    Name = 0,
    Category = 1,
    Unit = 2,
    CurrentQuantity = 3,
    PreviousQuantity = 4,
    Delta = 5
}

public sealed record ComparisonModeOption(bool CompareWithPrevious, string Label)
{
    public override string ToString() => Label;
}

public sealed class AnalyticsMaterialRowViewModel
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    private enum DeltaState
    {
        Neutral = 0,
        Positive = 1,
        Negative = 2
    }

    private readonly DeltaState _deltaState;
    private SolidColorBrush? _deltaBackgroundBrush;
    private SolidColorBrush? _deltaBorderBrush;
    private SolidColorBrush? _deltaForegroundBrush;

    public AnalyticsMaterialRowViewModel(MaterialConsumptionRowDto dto, bool showComparison)
    {
        MaterialId = dto.MaterialId;
        MaterialName = dto.MaterialName;
        CategoryId = dto.CategoryId;
        CategoryName = dto.CategoryName;
        CategoryColorHex = dto.CategoryColorHex;
        UnitShortName = dto.UnitShortName;
        DecimalPlaces = dto.DecimalPlaces;
        CurrentQuantity = dto.CurrentQuantity;
        PreviousQuantity = dto.PreviousQuantity;
        AbsoluteDelta = dto.AbsoluteDelta;
        PercentDelta = dto.PercentDelta;
        ShowComparison = showComparison;

        CurrentQuantityText = StockMaterialRowViewModel.FormatQuantity(dto.CurrentQuantity, dto.DecimalPlaces);
        PreviousQuantityText = showComparison
            ? StockMaterialRowViewModel.FormatQuantity(dto.PreviousQuantity, dto.DecimalPlaces)
            : "—";

        DeltaText = showComparison
            ? BuildDeltaText(dto.AbsoluteDelta, dto.PercentDelta, dto.DecimalPlaces)
            : "—";

        if (!showComparison || dto.AbsoluteDelta == 0m)
        {
            _deltaState = DeltaState.Neutral;
        }
        else if (dto.AbsoluteDelta > 0m)
        {
            _deltaState = DeltaState.Positive;
        }
        else
        {
            _deltaState = DeltaState.Negative;
        }
    }

    public int MaterialId { get; }

    public string MaterialName { get; }

    public int CategoryId { get; }

    public string CategoryName { get; }

    public string CategoryColorHex { get; }

    public string UnitShortName { get; }

    public int DecimalPlaces { get; }

    public decimal CurrentQuantity { get; }

    public decimal PreviousQuantity { get; }

    public decimal AbsoluteDelta { get; }

    public decimal? PercentDelta { get; }

    public bool ShowComparison { get; }

    public string CurrentQuantityText { get; }

    public string PreviousQuantityText { get; }

    public string DeltaText { get; }

    public SolidColorBrush DeltaBackgroundBrush => _deltaBackgroundBrush ??= new SolidColorBrush(_deltaState switch
    {
        DeltaState.Positive => Color.FromArgb(255, 255, 247, 237),
        DeltaState.Negative => Color.FromArgb(255, 236, 253, 245),
        _ => Color.FromArgb(0, 0, 0, 0)
    });

    public SolidColorBrush DeltaBorderBrush => _deltaBorderBrush ??= new SolidColorBrush(_deltaState switch
    {
        DeltaState.Positive => Color.FromArgb(255, 254, 215, 170),
        DeltaState.Negative => Color.FromArgb(255, 167, 243, 208),
        _ => Color.FromArgb(0, 0, 0, 0)
    });

    public SolidColorBrush DeltaForegroundBrush => _deltaForegroundBrush ??= new SolidColorBrush(_deltaState switch
    {
        DeltaState.Positive => Color.FromArgb(255, 194, 65, 12),
        DeltaState.Negative => Color.FromArgb(255, 4, 120, 87),
        _ => Color.FromArgb(255, 107, 114, 128)
    });

    private static string BuildDeltaText(decimal absoluteDelta, decimal? percentDelta, int decimalPlaces)
    {
        var absFormatted = StockMaterialRowViewModel.FormatQuantity(Math.Abs(absoluteDelta), decimalPlaces);
        var sign = absoluteDelta > 0m ? "+" : absoluteDelta < 0m ? "-" : string.Empty;

        var pctText = percentDelta switch
        {
            null when absoluteDelta > 0m => "нове",
            null => "—",
            _ => $"{(percentDelta.Value > 0m ? "+" : string.Empty)}{percentDelta.Value.ToString("0.0", UkCulture)}%"
        };

        return $"{sign}{absFormatted} ({pctText})";
    }
}

public sealed record AnalyticsDimensionDetailLineViewModel(string Text);

public sealed partial class AnalyticsDimensionRowViewModel : ObservableObject
{
    private readonly string? _colorHex;
    private SolidColorBrush? _dotBrush;
    private SolidColorBrush? _currentBarTextBrush;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChevronSymbol))]
    public partial bool IsExpanded { get; set; }

    public AnalyticsDimensionRowViewModel(
        string dimensionName,
        string metaSummaryText,
        string? colorHex,
        int currentCount,
        int previousCount,
        double currentRatio,
        double previousRatio,
        bool showComparison,
        IReadOnlyList<AnalyticsDimensionDetailLineViewModel> details)
    {
        DimensionName = dimensionName;
        MetaSummaryText = metaSummaryText;
        _colorHex = colorHex;
        HasColorDot = !string.IsNullOrWhiteSpace(colorHex);

        CurrentBarLabel = $"Поточний: {currentCount} поз.";
        PreviousBarLabel = $"Попередній: {previousCount} поз.";
        CurrentBarRatio = Math.Clamp(currentRatio, 0.0, 1.0);
        PreviousBarRatio = Math.Clamp(previousRatio, 0.0, 1.0);
        ShowComparison = showComparison;
        Details = details;
        HasDetails = details.Count > 0;
    }

    public string DimensionName { get; }

    public string MetaSummaryText { get; }

    public bool HasColorDot { get; }

    public SolidColorBrush DotBrush => _dotBrush ??= HasColorDot
        ? CategoryColorHelper.CreateSolidBrush(_colorHex)
        : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

    public string CurrentBarLabel { get; }

    public string PreviousBarLabel { get; }

    public double CurrentBarRatio { get; }

    public double PreviousBarRatio { get; }

    public bool ShowComparison { get; }

    public SolidColorBrush CurrentBarTextBrush => _currentBarTextBrush ??= new SolidColorBrush(
        CurrentBarRatio >= 0.35
            ? Color.FromArgb(255, 255, 255, 255)
            : Color.FromArgb(255, 31, 41, 55));

    public IReadOnlyList<AnalyticsDimensionDetailLineViewModel> Details { get; }

    public bool HasDetails { get; }

    public Symbol ChevronSymbol => IsExpanded ? Symbol.ChevronDown : Symbol.ChevronRight;
}

