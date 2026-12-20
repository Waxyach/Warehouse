using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Import;

namespace Warehouse.Views.Dialogs;

public sealed record ImportWarningRow(string RowBadge, string Message);

public sealed partial class ExcelImportDialog : ContentDialog
{
    private readonly IExcelImportService _importService;
    private readonly string _filePath;
    private bool _suppressOptionEvents;
    private ExcelImportPreviewDto _currentPreview;

    public ExcelImportDialog(IExcelImportService importService, ExcelImportPreviewDto initialPreview)
    {
        _importService = importService;
        _filePath = initialPreview.FilePath;
        _currentPreview = initialPreview;

        InitializeComponent();

        _suppressOptionEvents = true;
        try
        {
            if (initialPreview.CanReplaceStock)
            {
                ReplaceModeRadio.IsChecked = true;
            }
            else
            {
                AppendModeRadio.IsChecked = true;
            }

            MergeDuplicatesCheckBox.IsChecked = false;
            UseAppPaletteCheckBox.IsChecked = !initialPreview.ExcelHasDistinctCategoryColors;
            ApplyPreview(initialPreview);
        }
        finally
        {
            _suppressOptionEvents = false;
        }
    }

    public ExcelImportResultDto? ImportResult { get; private set; }

    private ExcelImportOptions BuildOptions() => new(
        Mode: ReplaceModeRadio.IsChecked == true ? ExcelImportMode.ReplaceStock : ExcelImportMode.AppendToExisting,
        MergeDuplicatesInCategory: MergeDuplicatesCheckBox.IsChecked == true,
        UseAppColorPalette: UseAppPaletteCheckBox.IsChecked == true);

    private void ApplyPreview(ExcelImportPreviewDto preview)
    {
        _currentPreview = preview;

        FileNameText.Text = preview.FileName;
        SheetInfoText.Text =
            $"Аркуш: «{preview.WorksheetName}» • Проскановано рядків: {preview.TotalDataRowsScanned} • Пропущено: {preview.SkippedRowsCount}";

        CategoriesCountText.Text = preview.CategoriesCount.ToString();
        MaterialsCountText.Text = preview.MaterialsCount.ToString();
        UnitsCountText.Text = $"{preview.MatchedUnitsCount + preview.NewUnitsCount} (+{preview.NewUnitsCount})";
        WarningsCountText.Text = preview.WarningsCount.ToString();

        ReplaceModeRadio.IsEnabled = preview.CanReplaceStock;
        if (!preview.CanReplaceStock)
        {
            ReplaceBlockedText.Text = preview.ReplaceBlockedReason ?? string.Empty;
            ReplaceBlockedBanner.Visibility = Visibility.Visible;
            if (ReplaceModeRadio.IsChecked == true)
            {
                _suppressOptionEvents = true;
                AppendModeRadio.IsChecked = true;
                _suppressOptionEvents = false;
            }
        }
        else
        {
            ReplaceBlockedBanner.Visibility = Visibility.Collapsed;
        }

        WarningsExpanderHeader.Text =
            $"Попередження та автовиправлення ({preview.WarningsCount}, автовиправлень: {preview.AutoFixesCount})";

        var warningRows = preview.Warnings
            .Select(w => new ImportWarningRow($"Ряд. {w.RowNumber}", w.Message))
            .ToList();

        WarningsRepeater.ItemsSource = warningRows;
        WarningsExpander.Visibility = warningRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = preview.MaterialsCount > 0 || preview.CategoriesCount > 0;
    }

    private async void OptionChanged_RefreshPreview(object sender, RoutedEventArgs e)
    {
        if (_suppressOptionEvents)
        {
            return;
        }

        await RefreshPreviewAsync();
    }

    private async Task RefreshPreviewAsync()
    {
        SetBusy(true);
        HideError();
        try
        {
            var result = await _importService.PreviewExcelImportAsync(_filePath, BuildOptions());
            if (result.IsFailure)
            {
                ShowError(result.Error!.Message);
                return;
            }

            ApplyPreview(result.Value);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        SetBusy(true);
        HideError();
        try
        {
            var result = await _importService.ExecuteExcelImportAsync(_filePath, BuildOptions());
            if (result.IsFailure)
            {
                ShowError(result.Error!.Message);
                args.Cancel = true;
                return;
            }

            ImportResult = result.Value;
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }
    }

    private void SetBusy(bool busy)
    {
        BusyRing.IsActive = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = !busy && (_currentPreview.MaterialsCount > 0 || _currentPreview.CategoriesCount > 0);
        ReplaceModeRadio.IsEnabled = !busy && _currentPreview.CanReplaceStock;
        AppendModeRadio.IsEnabled = !busy;
        MergeDuplicatesCheckBox.IsEnabled = !busy;
        UseAppPaletteCheckBox.IsEnabled = !busy;
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorBorder.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorTextBlock.Text = string.Empty;
        ErrorBorder.Visibility = Visibility.Collapsed;
    }
}

