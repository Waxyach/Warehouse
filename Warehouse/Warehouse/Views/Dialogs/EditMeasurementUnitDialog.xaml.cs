using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.ViewModels;

namespace Warehouse.Views.Dialogs;

public sealed partial class EditMeasurementUnitDialog : ContentDialog
{
    private readonly IDictionaryService _dictionaryService;
    private readonly MeasurementUnitDto? _unit;

    public EditMeasurementUnitDialog(
        IDictionaryService dictionaryService,
        MeasurementUnitDto? unit,
        IReadOnlyList<MeasurementUnitDto> allUnits)
    {
        _dictionaryService = dictionaryService;
        _unit = unit;

        InitializeComponent();

        var isCreate = unit is null;
        Title = isCreate ? "Нова одиниця вимірювання" : "Редагування одиниці вимірювання";
        PrimaryButtonText = isCreate ? "Створити" : "Зберегти";

        ShortNameTextBox.Text = unit?.ShortName ?? string.Empty;
        NameTextBox.Text = unit?.Name ?? string.Empty;

        var baseOptions = new List<BaseUnitOption> { new(null, "— (базова)") };
        foreach (var candidate in allUnits.Where(u => unit is null || u.Id != unit.Id))
        {
            baseOptions.Add(new BaseUnitOption(candidate.Id, $"{candidate.ShortName} ({candidate.Name})"));
        }

        BaseUnitComboBox.ItemsSource = baseOptions;
        BaseUnitComboBox.SelectedItem = unit is not null
            ? baseOptions.FirstOrDefault(o => o.UnitId == unit.BaseUnitId) ?? baseOptions[0]
            : baseOptions[0];

        FactorTextBox.Text = unit is not null
            ? unit.FactorToBase.ToString("0.####", CultureInfo.InvariantCulture)
            : "1";
        FactorTextBox.IsEnabled = unit?.BaseUnitId.HasValue == true;

        var precisionOptions = DictionaryUnitRowViewModel.CreateDecimalPlacesOptions();
        DecimalPlacesComboBox.ItemsSource = precisionOptions;
        DecimalPlacesComboBox.SelectedItem = unit is not null
            ? precisionOptions.FirstOrDefault(p => p.Value == unit.DecimalPlaces) ?? precisionOptions[0]
            : precisionOptions[0];
    }

    public string SavedUnitName { get; private set; } = string.Empty;

    public string UpdatedUnitName => SavedUnitName;

    private void BaseUnitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BaseUnitComboBox.SelectedItem is BaseUnitOption option)
        {
            var isDerived = option.UnitId.HasValue;
            FactorTextBox.IsEnabled = isDerived;
            if (!isDerived)
            {
                FactorTextBox.Text = "1";
            }
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            HideError();

            var shortName = ShortNameTextBox.Text?.Trim() ?? string.Empty;
            var name = NameTextBox.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(shortName) || string.IsNullOrWhiteSpace(name))
            {
                ShowError("Введіть скорочення та повну назву одиниці вимірювання.");
                args.Cancel = true;
                return;
            }

            var baseUnitId = (BaseUnitComboBox.SelectedItem as BaseUnitOption)?.UnitId;
            var factor = 1m;
            if (baseUnitId.HasValue)
            {
                if (!StockViewModel.TryParseDecimal(FactorTextBox.Text, out factor) || factor <= 0m)
                {
                    ShowError("Коефіцієнт переведення має бути додатним числом.");
                    args.Cancel = true;
                    return;
                }
            }

            var decimalPlaces = (DecimalPlacesComboBox.SelectedItem as DecimalPlacesOption)?.Value ?? 0;

            var request = new SaveMeasurementUnitRequest(name, shortName, decimalPlaces, baseUnitId, factor);
            var result = _unit is null
                ? await _dictionaryService.CreateUnitAsync(request)
                : await _dictionaryService.UpdateUnitAsync(_unit.Id, request);

            if (result.IsFailure)
            {
                ShowError(result.Error!.Message);
                args.Cancel = true;
                return;
            }

            SavedUnitName = $"{result.Value.Name} ({result.Value.ShortName})";
        }
        finally
        {
            deferral.Complete();
        }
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

