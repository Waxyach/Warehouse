using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Warehouse.ViewModels;
using Warehouse.Views.Dialogs;
using Windows.UI;

namespace Warehouse.Views;

public sealed partial class StatisticsPage : UserControl
{
    private static readonly SolidColorBrush ActiveBg = new(Color.FromArgb(255, 31, 41, 55));
    private static readonly SolidColorBrush ActiveFg = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush InactiveBg = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush InactiveFg = new(Color.FromArgb(255, 55, 65, 81));

    private static readonly SolidColorBrush PrimaryHeaderFg = new(Color.FromArgb(255, 17, 24, 39));
    private static readonly SolidColorBrush SecondaryHeaderFg = new(Color.FromArgb(255, 75, 85, 99));

    public StatisticsPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<StatisticsViewModel>();
        InitializeComponent();

        ViewModel.VisualStateChanged += SyncVisualStates;
        SyncVisualStates();
    }

    public StatisticsViewModel ViewModel { get; }

    private async void WeekPresetButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ApplyPresetAsync(StatisticsPreset.Week);

    private async void MonthPresetButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ApplyPresetAsync(StatisticsPreset.Month);

    private async void QuarterPresetButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.ApplyPresetAsync(StatisticsPreset.Quarter);

    private void EquipmentDimButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SelectDimensionTab(StatisticsDimensionTab.Equipment);

    private void CategoryDimButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SelectDimensionTab(StatisticsDimensionTab.Category);

    private void AssigneeDimButton_Click(object sender, RoutedEventArgs e) =>
        ViewModel.SelectDimensionTab(StatisticsDimensionTab.Assignee);

    private void DimensionRowHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AnalyticsDimensionRowViewModel row } && row.HasDetails)
        {
            row.IsExpanded = !row.IsExpanded;
        }
    }

    private void SortName_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSort(StatisticsSortColumn.Name);

    private void SortCategory_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSort(StatisticsSortColumn.Category);

    private void SortUnit_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSort(StatisticsSortColumn.Unit);

    private void SortCurrent_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSort(StatisticsSortColumn.CurrentQuantity);

    private void SortPrevious_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSort(StatisticsSortColumn.PreviousQuantity);

    private void SortDelta_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSort(StatisticsSortColumn.Delta);

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new AnalyticsPdfExportDialog(
            ViewModel.ExportPeriodSummary,
            ViewModel.ExportFilterSummary,
            ViewModel.ActiveExportDimension,
            ViewModel.ActiveExportDimensionLabel,
            ViewModel.CompareWithPrevious,
            ViewModel.SelectedFilterCategory?.CategoryId)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ExportPdfWithOptionsAsync(dialog.BuildOptions());
        }
    }

    private void SyncVisualStates()
    {
        StyleSegmentButton(WeekPresetButton, ViewModel.ActivePreset == StatisticsPreset.Week);
        StyleSegmentButton(MonthPresetButton, ViewModel.ActivePreset == StatisticsPreset.Month);
        StyleSegmentButton(QuarterPresetButton, ViewModel.ActivePreset == StatisticsPreset.Quarter);

        StyleSegmentButton(EquipmentDimButton, ViewModel.SelectedDimensionTab == StatisticsDimensionTab.Equipment);
        StyleSegmentButton(CategoryDimButton, ViewModel.SelectedDimensionTab == StatisticsDimensionTab.Category);
        StyleSegmentButton(AssigneeDimButton, ViewModel.SelectedDimensionTab == StatisticsDimensionTab.Assignee);

        UpdateSortHeader(SortNameHeader, "Назва матеріалу", StatisticsSortColumn.Name);
        UpdateSortHeader(SortCategoryHeader, "Категорія", StatisticsSortColumn.Category);
        UpdateSortHeader(SortUnitHeader, "Од. вим.", StatisticsSortColumn.Unit);
        UpdateSortHeader(SortCurrentHeader, "Поточний", StatisticsSortColumn.CurrentQuantity);
        UpdateSortHeader(SortPreviousHeader, "Попередній", StatisticsSortColumn.PreviousQuantity);
        UpdateSortHeader(SortDeltaHeader, "Зміна (Δ)", StatisticsSortColumn.Delta);
    }

    private static readonly SolidColorBrush ActiveHoverBg = new(Color.FromArgb(255, 51, 65, 85));
    private static readonly SolidColorBrush ActivePressedBg = new(Color.FromArgb(255, 15, 23, 42));

    private static void StyleSegmentButton(Button button, bool isActive)
    {
        button.Background = isActive ? ActiveBg : InactiveBg;
        button.Foreground = isActive ? ActiveFg : InactiveFg;
        button.FontWeight = isActive
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;

        if (isActive)
        {
            button.Resources["ButtonBackground"] = ActiveBg;
            button.Resources["ButtonBackgroundPointerOver"] = ActiveHoverBg;
            button.Resources["ButtonBackgroundPressed"] = ActivePressedBg;
            button.Resources["ButtonForeground"] = ActiveFg;
            button.Resources["ButtonForegroundPointerOver"] = ActiveFg;
            button.Resources["ButtonForegroundPressed"] = ActiveFg;
        }
        else
        {
            button.Resources.Remove("ButtonBackground");
            button.Resources.Remove("ButtonBackgroundPointerOver");
            button.Resources.Remove("ButtonBackgroundPressed");
            button.Resources.Remove("ButtonForeground");
            button.Resources.Remove("ButtonForegroundPointerOver");
            button.Resources.Remove("ButtonForegroundPressed");
        }
    }

    private void UpdateSortHeader(TextBlock header, string baseTitle, StatisticsSortColumn col)
    {
        if (ViewModel.SortColumn == col)
        {
            header.Text = $"{baseTitle} {(ViewModel.SortDescending ? "↓" : "↑")}";
            header.Foreground = PrimaryHeaderFg;
        }
        else
        {
            header.Text = $"{baseTitle} ↕";
            header.Foreground = SecondaryHeaderFg;
        }
    }
}

