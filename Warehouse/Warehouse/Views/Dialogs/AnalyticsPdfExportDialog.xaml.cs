using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Export;

namespace Warehouse.Views.Dialogs;

public sealed partial class AnalyticsPdfExportDialog : ContentDialog
{
    private readonly AnalyticsExportDimension _activeDimension;
    private readonly bool _compareWithPrevious;
    private readonly int? _categoryId;

    public AnalyticsPdfExportDialog(
        string periodSummary,
        string filterSummary,
        AnalyticsExportDimension activeDimension,
        string activeDimensionLabel,
        bool compareWithPrevious,
        int? categoryId)
    {
        _activeDimension = activeDimension;
        _compareWithPrevious = compareWithPrevious;
        _categoryId = categoryId;

        InitializeComponent();

        PeriodInfoText.Text = periodSummary;
        FilterInfoText.Text = filterSummary;
        DimensionBreakdownCheckBox.Content = $"Деталізація розрізу ({activeDimensionLabel})";
        UpdatePrimaryButtonState();
    }

    public AnalyticsPdfExportOptions BuildOptions() => new(
        IncludeMaterialsTable: MaterialsCheckBox.IsChecked == true,
        IncludeCategorySummary: CategorySummaryCheckBox.IsChecked == true,
        IncludeDimensionBreakdown: DimensionBreakdownCheckBox.IsChecked == true,
        ActiveDimension: _activeDimension,
        CompareWithPrevious: _compareWithPrevious,
        CategoryId: _categoryId);

    private void SectionCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdatePrimaryButtonState();
    }

    private void UpdatePrimaryButtonState()
    {
        if (MaterialsCheckBox is null || CategorySummaryCheckBox is null || DimensionBreakdownCheckBox is null)
        {
            return;
        }

        IsPrimaryButtonEnabled = MaterialsCheckBox.IsChecked == true
            || CategorySummaryCheckBox.IsChecked == true
            || DimensionBreakdownCheckBox.IsChecked == true;
    }
}

