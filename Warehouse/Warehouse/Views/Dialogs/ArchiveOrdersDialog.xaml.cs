using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.RepairOrders;

namespace Warehouse.Views.Dialogs;

public sealed partial class ArchiveOrdersDialog : ContentDialog
{
    private readonly IRepairOrderArchiveService _archiveService;
    private bool _isInitialized;

    public ArchiveOrdersDialog(IRepairOrderArchiveService archiveService)
    {
        _archiveService = archiveService;
        InitializeComponent();

        CustomFromPicker.Date = new DateTimeOffset(DateTime.Today.AddYears(-1));
        CustomToPicker.Date = new DateTimeOffset(DateTime.Today.AddMonths(-3));

        _isInitialized = true;
        Loaded += ArchiveOrdersDialog_Loaded;
    }

    public bool IsExportAndPurgeSelected => ExportAndPurgeRadio.IsChecked == true;

    public int MatchedCount { get; private set; }

    public ArchiveOrdersRangeRequest SelectedRange => BuildRangeRequest();

    private async void ArchiveOrdersDialog_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshCountAsync();
    }

    private async void PeriodOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
        {
            return;
        }

        CustomRangePanel.Visibility = CustomRangeRadio.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;

        await RefreshCountAsync();
    }

    private async void CustomDate_Changed(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (!_isInitialized || CustomRangeRadio.IsChecked != true)
        {
            return;
        }

        await RefreshCountAsync();
    }

    private async void ActionOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
        {
            return;
        }

        PrimaryButtonText = IsExportAndPurgeSelected
            ? "Вивантажити та очистити"
            : "Перенести в архів";

        await RefreshCountAsync();
    }

    private ArchiveOrdersRangeRequest BuildRangeRequest()
    {
        var includeAlreadyArchived = IsExportAndPurgeSelected;
        var today = DateTime.Today;

        if (Preset3MonthsRadio.IsChecked == true)
        {
            return new ArchiveOrdersRangeRequest(
                ClosedFrom: null,
                ClosedTo: today.AddMonths(-3),
                IncludeAlreadyArchived: includeAlreadyArchived);
        }

        if (Preset6MonthsRadio.IsChecked == true)
        {
            return new ArchiveOrdersRangeRequest(
                ClosedFrom: null,
                ClosedTo: today.AddMonths(-6),
                IncludeAlreadyArchived: includeAlreadyArchived);
        }

        if (Preset1YearRadio.IsChecked == true)
        {
            return new ArchiveOrdersRangeRequest(
                ClosedFrom: null,
                ClosedTo: today.AddYears(-1),
                IncludeAlreadyArchived: includeAlreadyArchived);
        }

        return new ArchiveOrdersRangeRequest(
            ClosedFrom: CustomFromPicker.Date?.DateTime.Date,
            ClosedTo: CustomToPicker.Date?.DateTime.Date,
            IncludeAlreadyArchived: includeAlreadyArchived);
    }

    private async Task RefreshCountAsync()
    {
        MatchedCountText.Text = "Підрахунок закритих відомостей...";
        IsPrimaryButtonEnabled = false;

        try
        {
            var range = BuildRangeRequest();
            MatchedCount = await _archiveService.CountArchivableOrdersAsync(range);
            MatchedCountText.Text = $"Знайдено закритих відомостей за вибраний період: {MatchedCount}";
            IsPrimaryButtonEnabled = MatchedCount > 0;
        }
        catch (Exception ex)
        {
            MatchedCount = 0;
            MatchedCountText.Text = $"Помилка підрахунку: {ex.Message}";
            IsPrimaryButtonEnabled = false;
        }
    }
}

