using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.ViewModels;
using Warehouse.Views.Dialogs;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Warehouse.Views;

public sealed partial class StockPage : UserControl
{
    private const string DragPayloadKey = "WarehouseStockDragPayload";

    private sealed record DragPayload(bool IsCategory, int CategoryId, IReadOnlyList<int> MaterialIds);

    private readonly HashSet<UIElement> _bindingContainers = [];
    private DragPayload? _activeDragPayload;

    public StockPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<StockViewModel>();
        InitializeComponent();
    }

    public StockViewModel ViewModel { get; }

    #region Гарячі клавіші

    private void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox)
        {
            return;
        }

        if (ViewModel.UndoCommand.CanExecute(null))
        {
            ViewModel.UndoCommand.Execute(null);
            args.Handled = true;
        }
    }

    private void RedoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox)
        {
            return;
        }

        if (ViewModel.RedoCommand.CanExecute(null))
        {
            ViewModel.RedoCommand.Execute(null);
            args.Handled = true;
        }
    }

    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchTextBox.Focus(FocusState.Programmatic);
        SearchTextBox.SelectAll();
        args.Handled = true;
    }

    private void SelectAllAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox)
        {
            return;
        }

        ViewModel.SetAllSelected(true);
        args.Handled = true;
    }

    private void EscapeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (XamlRoot is not null && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), SearchTextBox))
        {
            if (!string.IsNullOrEmpty(ViewModel.SearchText))
            {
                ViewModel.SearchText = string.Empty;
                args.Handled = true;
                return;
            }
        }

        if (ViewModel.HasSelection)
        {
            ViewModel.ClearSelectionCommand.Execute(null);
            args.Handled = true;
        }
    }

    private async void RefreshAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await ViewModel.RefreshAsync();
    }

    #endregion

    #region Панель інструментів і діалоги

    private void SelectAllCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb)
        {
            ViewModel.SetAllSelected(cb.IsChecked == true);
        }
    }

    private void BulkMoveDropDownButton_Click(object sender, RoutedEventArgs e)
    {
        BulkMoveMenuFlyout.Items.Clear();
        foreach (var category in ViewModel.AllCategories)
        {
            var item = new MenuFlyoutItem { Text = category.Name };
            var targetCategoryId = category.Id;
            item.Click += async (_, _) => await ViewModel.MoveSelectedMaterialsToCategoryAsync(targetCategoryId);
            BulkMoveMenuFlyout.Items.Add(item);
        }
    }

    private async void AddMaterialButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        if (ViewModel.AllCategories.Count == 0 || ViewModel.AllUnits.Count == 0)
        {
            ViewModel.WindowService.ShowNotification(
                "Спочатку створіть хоча б одну категорію та одиницю вимірювання.",
                InfoBarSeverity.Warning);
            return;
        }

        var dialog = new CreateMaterialDialog(
            ViewModel.StockService,
            ViewModel.AllCategories,
            ViewModel.AllUnits,
            ViewModel.SelectedFilterCategory?.CategoryId)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Матеріал «{dialog.CreatedMaterialName}» додано на склад.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void AddCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new CategoryDialog(ViewModel.DictionaryService, existingCategory: null)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Категорію «{dialog.SavedCategoryName}» створено.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void EditCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StockCategoryRowViewModel categoryRow }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var existing = ViewModel.AllCategories.FirstOrDefault(c => c.Id == categoryRow.CategoryId);
        if (existing is null)
        {
            return;
        }

        var dialog = new CategoryDialog(ViewModel.DictionaryService, existing)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Категорію «{dialog.SavedCategoryName}» оновлено.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void EditMaterialButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StockMaterialRowViewModel materialRow }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new EditMaterialDialog(
            ViewModel.StockService,
            materialRow,
            ViewModel.AllCategories,
            ViewModel.AllUnits)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Матеріал «{dialog.UpdatedMaterialName}» оновлено.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void DeleteMaterialButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StockMaterialRowViewModel materialRow }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "Видалення матеріалу",
            Content = $"Видалити «{materialRow.Name}» зі складу? Цю дію не можна скасувати.",
            PrimaryButtonText = "Видалити",
            CloseButtonText = "Скасувати",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        var choice = await confirm.ShowAsync();
        if (choice == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteMaterialAsync(materialRow);
        }
    }

    #endregion

    #region Елементи рядків таблиці

    private void CategoryChevronButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockCategoryRowViewModel categoryRow })
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () => ViewModel.ToggleCategoryExpand(categoryRow));
        }
    }

    private void CategoryHeader_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StockCategoryRowViewModel categoryRow } container)
        {
            return;
        }

        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject, container, includeCheckBox: true))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () => ViewModel.ToggleCategoryExpand(categoryRow));
        e.Handled = true;
    }

    private void MaterialCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockMaterialRowViewModel materialRow } fe
            && !materialRow.IsUpdatingFromBinding
            && !IsContainerBinding(fe))
        {
            var isShift = IsModifierKeyDown(VirtualKey.Shift);
            var isCtrl = IsModifierKeyDown(VirtualKey.Control);
            ViewModel.HandleMaterialSelectionClick(materialRow, isShift, isCtrl, isCheckboxClick: true);
        }
    }

    private void MaterialRow_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StockMaterialRowViewModel materialRow } container)
        {
            return;
        }

        var point = e.GetCurrentPoint(container);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject, container, includeCheckBox: true))
        {
            return;
        }

        var isShift = IsModifierKeyDown(VirtualKey.Shift);
        var isCtrl = IsModifierKeyDown(VirtualKey.Control);
        if (!isShift && !isCtrl)
        {
            return;
        }

        ViewModel.HandleMaterialSelectionClick(materialRow, isShift, isCtrl, isCheckboxClick: false);
        e.Handled = true;
    }

    private static bool IsModifierKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static bool IsInsideInteractiveControl(DependencyObject? source, DependencyObject stopAt, bool includeCheckBox)
    {
        var current = source;
        while (current is not null && current != stopAt)
        {
            if (current is Button or TextBox or ComboBox || (includeCheckBox && current is CheckBox))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private async void IncrementButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockMaterialRowViewModel materialRow })
        {
            await ViewModel.IncrementMaterialAsync(materialRow);
        }
    }

    private async void DecrementButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockMaterialRowViewModel materialRow })
        {
            await ViewModel.DecrementMaterialAsync(materialRow);
        }
    }

    private async void RevertRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockMaterialRowViewModel materialRow })
        {
            await ViewModel.RevertMaterialRowAsync(materialRow);
        }
    }

    private void StockItemsRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        _bindingContainers.Add(args.Element);

        if (args.Element is FrameworkElement root && root.DataContext is StockMaterialRowViewModel materialRow)
        {
            materialRow.IsUpdatingFromBinding = true;
            try
            {
                if (root.FindName("InlineUnitComboBox") is ComboBox unitCombo)
                {
                    // Спочатку задаємо ItemsSource, а потім SelectedItem, щоб при перевикористанні контейнера вибір не скидався в null.
                    unitCombo.ItemsSource = materialRow.CompatibleUnits;
                    unitCombo.SelectedItem = materialRow.CompatibleUnits.FirstOrDefault(u => u.Id == materialRow.UnitId)
                        ?? materialRow.SelectedUnit;
                }
            }
            finally
            {
                materialRow.IsUpdatingFromBinding = false;
            }
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            _bindingContainers.Remove(args.Element);
        });
    }

    private void StockItemsRepeater_ElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        _bindingContainers.Add(args.Element);
        if (args.Element is FrameworkElement root && root.DataContext is StockMaterialRowViewModel materialRow)
        {
            materialRow.IsUpdatingFromBinding = true;
        }
    }

    private bool IsContainerBinding(DependencyObject source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is UIElement el && _bindingContainers.Contains(el))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void InlineUnitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || e.RemovedItems.Count == 0)
        {
            return;
        }

        if (sender is not ComboBox { DataContext: StockMaterialRowViewModel materialRow } comboBox)
        {
            return;
        }

        if (materialRow.IsUpdatingFromBinding || IsContainerBinding(comboBox))
        {
            return;
        }

        if (comboBox.SelectedItem is not MeasurementUnitDto selectedUnit)
        {
            return;
        }

        // Ігноруємо повторне спрацювання для вже обраної одиниці.
        if (selectedUnit.Id == materialRow.UnitId)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, async () =>
        {
            await ViewModel.ChangeMaterialUnitInlineAsync(materialRow, selectedUnit);
        });
    }

    private void InlineQuantityTextBox_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        if (sender.DataContext is not StockMaterialRowViewModel row)
        {
            return;
        }

        var text = args.NewText;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var allowDecimal = row.UnitDecimalPlaces > 0;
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

    private async void InlineQuantityTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: StockMaterialRowViewModel row } textBox)
        {
            return;
        }

        if (row.IsUpdatingFromBinding || IsContainerBinding(textBox))
        {
            return;
        }

        if (string.Equals(textBox.Text, row.QuantityText, StringComparison.Ordinal))
        {
            return;
        }

        var committed = await ViewModel.CommitInlineQuantityAsync(row, textBox.Text);
        textBox.Text = committed;
    }

    private async void InlineQuantityTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: StockMaterialRowViewModel row } textBox)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            var committed = await ViewModel.CommitInlineQuantityAsync(row, textBox.Text);
            textBox.Text = committed;
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            textBox.Text = row.QuantityText;
            e.Handled = true;
        }
    }

    #endregion

    #region Перетягування категорій і матеріалів

    private void Row_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is not FrameworkElement element)
        {
            args.Cancel = true;
            return;
        }

        if (element.DataContext is StockCategoryRowViewModel categoryRow)
        {
            _activeDragPayload = new DragPayload(IsCategory: true, categoryRow.CategoryId, []);
            args.Data.Properties[DragPayloadKey] = _activeDragPayload;
            args.Data.SetText(categoryRow.Name);
            args.Data.RequestedOperation = DataPackageOperation.Move;
        }
        else if (element.DataContext is StockMaterialRowViewModel materialRow)
        {
            var ids = ViewModel.GetDragMaterialIds(materialRow);
            _activeDragPayload = new DragPayload(IsCategory: false, materialRow.CategoryId, ids);
            args.Data.Properties[DragPayloadKey] = _activeDragPayload;
            args.Data.SetText(ids.Count > 1 ? $"{materialRow.Name} (+{ids.Count - 1})" : materialRow.Name);
            args.Data.RequestedOperation = DataPackageOperation.Move;
        }
        else
        {
            args.Cancel = true;
        }
    }

    private void Row_DragOver(object sender, DragEventArgs e)
    {
        if (_activeDragPayload is null || sender is not FrameworkElement element)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        if (_activeDragPayload.IsCategory)
        {
            if (element.DataContext is StockCategoryRowViewModel targetCat
                && targetCat.CategoryId != _activeDragPayload.CategoryId)
            {
                e.AcceptedOperation = DataPackageOperation.Move;
                e.DragUIOverride.Caption = $"Перемістити перед «{targetCat.Name}»";
                e.DragUIOverride.IsCaptionVisible = true;
                e.DragUIOverride.IsGlyphVisible = false;
                targetCat.IsDragOver = true;
                return;
            }

            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        // Матеріал можна перетягнути як на заголовок категорії, так і на будь-який її рядок.
        var targetCategoryId = element.DataContext switch
        {
            StockCategoryRowViewModel cat => cat.CategoryId,
            StockMaterialRowViewModel mat => mat.CategoryId,
            _ => -1
        };

        if (targetCategoryId > 0 && element.DataContext is StockRowViewModel targetRow)
        {
            var targetName = ViewModel.AllCategories.FirstOrDefault(c => c.Id == targetCategoryId)?.Name ?? string.Empty;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.Caption = _activeDragPayload.MaterialIds.Count > 1
                ? $"Перенести ({_activeDragPayload.MaterialIds.Count} поз.) у «{targetName}»"
                : $"Перенести у «{targetName}»";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = false;
            targetRow.IsDragOver = true;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private void Row_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockRowViewModel row })
        {
            row.IsDragOver = false;
        }
    }

    private async void Row_Drop(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockRowViewModel targetRow })
        {
            targetRow.IsDragOver = false;
        }

        var payload = _activeDragPayload;
        _activeDragPayload = null;

        if (payload is null || sender is not FrameworkElement element)
        {
            return;
        }

        if (payload.IsCategory && element.DataContext is StockCategoryRowViewModel targetCat)
        {
            await ViewModel.ReorderCategoriesAsync(payload.CategoryId, targetCat.CategoryId);
            return;
        }

        if (!payload.IsCategory)
        {
            var targetCategoryId = element.DataContext switch
            {
                StockCategoryRowViewModel cat => cat.CategoryId,
                StockMaterialRowViewModel mat => mat.CategoryId,
                _ => -1
            };

            if (targetCategoryId > 0)
            {
                await ViewModel.MoveMaterialsToCategoryAsync(payload.MaterialIds, targetCategoryId);
            }
        }
    }

    private void Row_DropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        _activeDragPayload = null;
        ViewModel.ClearAllDragIndicators();
    }

    #endregion
}

