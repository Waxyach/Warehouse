using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Stock;
using Warehouse.ViewModels;

namespace Warehouse.Views.Dialogs;

public sealed partial class EditMaterialDialog : ContentDialog
{
    private readonly IStockService _stockService;
    private readonly StockMaterialRowViewModel _material;
    private readonly MeasurementUnitDto? _originalUnit;

    public EditMaterialDialog(
        IStockService stockService,
        StockMaterialRowViewModel material,
        IReadOnlyList<CategoryDto> categories,
        IReadOnlyList<MeasurementUnitDto> units)
    {
        _stockService = stockService;
        _material = material;
        _originalUnit = units.FirstOrDefault(u => u.Id == material.UnitId);

        InitializeComponent();

        NameTextBox.Text = material.Name;

        CategoryComboBox.ItemsSource = categories;
        CategoryComboBox.SelectedItem = categories.FirstOrDefault(c => c.Id == material.CategoryId);

        UnitComboBox.ItemsSource = units;
        UnitComboBox.SelectedItem = _originalUnit;
    }

    public string UpdatedMaterialName { get; private set; } = string.Empty;

    private async void UnitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        HideError();

        if (UnitComboBox.SelectedItem is not MeasurementUnitDto newUnit
            || _originalUnit is null
            || newUnit.Id == _originalUnit.Id)
        {
            UnitHintBorder.Visibility = Visibility.Collapsed;
            return;
        }

        if (newUnit.RootUnitId == _originalUnit.RootUnitId)
        {
            var converted = await _stockService.ConvertQuantityAsync(
                _material.Quantity,
                _originalUnit.Id,
                newUnit.Id,
                roundToTarget: true);

            if (converted.IsSuccess)
            {
                var oldFormatted = StockMaterialRowViewModel.FormatQuantity(_material.Quantity, _originalUnit.DecimalPlaces);
                var newFormatted = StockMaterialRowViewModel.FormatQuantity(converted.Value, newUnit.DecimalPlaces);
                UnitHintTextBlock.Text =
                    $"Залишок буде автоматично перераховано: {oldFormatted} {_originalUnit.ShortName} → {newFormatted} {newUnit.ShortName}.";
                UnitHintBorder.Visibility = Visibility.Visible;
            }
        }
        else
        {
            if (_material.Quantity > 0m || !_material.CanDelete)
            {
                UnitHintBorder.Visibility = Visibility.Collapsed;
                ShowError(
                    $"Одиниця «{newUnit.ShortName}» несумісна з «{_originalUnit.ShortName}». " +
                    "Зміна на несумісну одиницю можлива лише за нульового залишку та відсутності згадок у відомостях.");
            }
            else
            {
                UnitHintTextBlock.Text =
                    $"Одиниця «{newUnit.ShortName}» належить до іншої групи, але зміна дозволена, оскільки залишок дорівнює 0 і матеріал не використовується у відомостях.";
                UnitHintBorder.Visibility = Visibility.Visible;
            }
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            HideError();

            var name = NameTextBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                ShowError("Введіть назву матеріалу.");
                args.Cancel = true;
                return;
            }

            if (CategoryComboBox.SelectedItem is not CategoryDto category)
            {
                ShowError("Оберіть категорію.");
                args.Cancel = true;
                return;
            }

            if (UnitComboBox.SelectedItem is not MeasurementUnitDto unit)
            {
                ShowError("Оберіть одиницю вимірювання.");
                args.Cancel = true;
                return;
            }

            var result = await _stockService.UpdateMaterialAsync(
                _material.MaterialId,
                new UpdateMaterialRequest(name, category.Id, unit.Id));

            if (result.IsFailure)
            {
                ShowError(result.Error!.Message);
                args.Cancel = true;
                return;
            }

            UpdatedMaterialName = result.Value.Name;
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

