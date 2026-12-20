using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.Helpers;
using Windows.UI;
using FluentSymbol = FluentIcons.Common.Symbol;
using FluentSymbolIcon = FluentIcons.WinUI.SymbolIcon;

namespace Warehouse.Views.Dialogs;

public sealed partial class CategoryDialog : ContentDialog
{
    private readonly IDictionaryService _dictionaryService;
    private readonly CategoryDto? _existingCategory;
    private readonly List<(string Hex, Button Button, FluentSymbolIcon CheckIcon)> _presetControls = [];

    private string _selectedHex;
    private bool _isSyncingColor;

    public CategoryDialog(IDictionaryService dictionaryService, CategoryDto? existingCategory)
    {
        _dictionaryService = dictionaryService;
        _existingCategory = existingCategory;
        _selectedHex = existingCategory?.ColorHex ?? "#3B82F6";

        InitializeComponent();

        if (existingCategory is not null)
        {
            Title = "Редагування категорії";
            PrimaryButtonText = "Зберегти";
            NameTextBox.Text = existingCategory.Name;
        }
        else
        {
            Title = "Нова категорія";
            PrimaryButtonText = "Створити";
        }

        BuildPresetButtons();
        ApplyColor(_selectedHex, syncColorPicker: true);
        UpdatePreviewName();
    }

    public string SavedCategoryName { get; private set; } = string.Empty;

    private void BuildPresetButtons()
    {
        PresetsPanel.Children.Clear();
        _presetControls.Clear();

        foreach (var preset in CategoryColorHelper.CreatePresets())
        {
            var checkIcon = new FluentSymbolIcon
            {
                Symbol = FluentSymbol.Checkmark,
                FontSize = 14,
                Foreground = new SolidColorBrush(Colors.White),
                Visibility = Visibility.Collapsed
            };

            var button = new Button
            {
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15),
                Background = preset.Brush,
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                Content = checkIcon
            };

            ToolTipService.SetToolTip(button, preset.Name);

            var hex = preset.Hex;
            button.Click += (_, _) => ApplyColor(hex, syncColorPicker: true);

            _presetControls.Add((hex, button, checkIcon));
            PresetsPanel.Children.Add(button);
        }
    }

    private void ApplyColor(string hex, bool syncColorPicker)
    {
        _selectedHex = hex.ToUpperInvariant();
        var color = CategoryColorHelper.ParseHex(_selectedHex);

        if (syncColorPicker)
        {
            _isSyncingColor = true;
            try
            {
                CategoryColorPicker.Color = color;
            }
            finally
            {
                _isSyncingColor = false;
            }
        }

        foreach (var (presetHex, _, checkIcon) in _presetControls)
        {
            checkIcon.Visibility = string.Equals(presetHex, _selectedHex, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        PreviewDot.Fill = CategoryColorHelper.CreateSolidBrush(_selectedHex);
        PreviewHeaderBorder.Background = CategoryColorHelper.CreateCategoryHeaderBrush(_selectedHex);
        PreviewRowBorder.Background = CategoryColorHelper.CreateMaterialRowBrush(_selectedHex);
    }

    private void CategoryColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isSyncingColor)
        {
            return;
        }

        var hex = CategoryColorHelper.ToHex(args.NewColor);
        ApplyColor(hex, syncColorPicker: false);
    }

    private void NameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePreviewName();
    }

    private void UpdatePreviewName()
    {
        var text = NameTextBox.Text?.Trim();
        PreviewNameTextBlock.Text = string.IsNullOrWhiteSpace(text) ? "Назва категорії" : text;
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
                ShowError("Введіть назву категорії.");
                args.Cancel = true;
                return;
            }

            var request = new SaveCategoryRequest(name, _selectedHex, _existingCategory?.SortOrder);
            var result = _existingCategory is null
                ? await _dictionaryService.CreateCategoryAsync(request)
                : await _dictionaryService.UpdateCategoryAsync(_existingCategory.Id, request);

            if (result.IsFailure)
            {
                ShowError(result.Error!.Message);
                args.Cancel = true;
                return;
            }

            SavedCategoryName = result.Value.Name;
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
