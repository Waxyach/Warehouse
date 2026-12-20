using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Core.Contracts.Stock;
using Warehouse.ViewModels;

namespace Warehouse.Views.Dialogs;

public sealed partial class CreateMaterialDialog : ContentDialog
{
    private readonly IStockService _stockService;

    public CreateMaterialDialog(
        IStockService stockService,
        IReadOnlyList<CategoryDto> categories,
        IReadOnlyList<MeasurementUnitDto> units,
        int? preselectedCategoryId = null)
    {
        _stockService = stockService;
        InitializeComponent();

        CategoryComboBox.ItemsSource = categories;
        CategoryComboBox.SelectedItem = preselectedCategoryId.HasValue
            ? categories.FirstOrDefault(c => c.Id == preselectedCategoryId.Value) ?? categories.FirstOrDefault()
            : categories.FirstOrDefault();

        UnitComboBox.ItemsSource = units;
        UnitComboBox.SelectedItem = units.FirstOrDefault();
    }

    public string CreatedMaterialName { get; private set; } = string.Empty;

    private void UnitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UnitComboBox.SelectedItem is MeasurementUnitDto unit
            && unit.DecimalPlaces == 0
            && StockViewModel.TryParseDecimal(InitialQuantityTextBox.Text, out var parsed))
        {
            InitialQuantityTextBox.Text = ((int)decimal.Truncate(parsed)).ToString();
        }
    }

    private void InitialQuantityTextBox_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        var text = args.NewText;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var allowDecimal = UnitComboBox.SelectedItem is MeasurementUnitDto { DecimalPlaces: > 0 };
        var hasSeparator = false;

        foreach (var ch in text)
        {
            if (char.IsDigit(ch))
            {
                continue;
            }

            if (allowDecimal && (ch == ',' || ch == '.') && !hasSeparator)
            {
                hasSeparator = true;
                continue;
            }

            args.Cancel = true;
            return;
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

            var qtyText = string.IsNullOrWhiteSpace(InitialQuantityTextBox.Text) ? "0" : InitialQuantityTextBox.Text;
            if (!StockViewModel.TryParseDecimal(qtyText, out var initialQuantity) || initialQuantity < 0m)
            {
                ShowError("Початковий залишок має бути невід'ємним числом.");
                args.Cancel = true;
                return;
            }

            var result = await _stockService.CreateMaterialAsync(
                new CreateMaterialRequest(name, category.Id, unit.Id, initialQuantity));

            if (result.IsFailure)
            {
                ShowError(result.Error!.Message);
                args.Cancel = true;
                return;
            }

            CreatedMaterialName = result.Value.Name;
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

