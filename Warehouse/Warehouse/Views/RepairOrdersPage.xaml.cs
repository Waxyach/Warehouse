using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Warehouse.Core.Common;
using Warehouse.Core.Contracts.Dictionaries;
using Warehouse.ViewModels;
using Warehouse.Views.Dialogs;
using Windows.System;
using Windows.UI;

namespace Warehouse.Views;

public sealed partial class RepairOrdersPage : UserControl
{
    private static readonly SolidColorBrush SegmentActiveBg = new(Color.FromArgb(255, 31, 41, 55));
    private static readonly SolidColorBrush SegmentActiveFg = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush SegmentInactiveBg = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush SegmentInactiveFg = new(Color.FromArgb(255, 55, 65, 81));

    private static readonly SolidColorBrush ClosedBadgeBg = new(Color.FromArgb(255, 236, 253, 245));
    private static readonly SolidColorBrush ClosedBadgeBorder = new(Color.FromArgb(255, 167, 243, 208));
    private static readonly SolidColorBrush ClosedBadgeFg = new(Color.FromArgb(255, 4, 120, 87));

    private static readonly SolidColorBrush ActiveBadgeBg = new(Color.FromArgb(255, 239, 246, 255));
    private static readonly SolidColorBrush ActiveBadgeBorder = new(Color.FromArgb(255, 191, 219, 254));
    private static readonly SolidColorBrush ActiveBadgeFg = new(Color.FromArgb(255, 29, 78, 216));

    private static readonly SolidColorBrush DraftBadgeBg = new(Color.FromArgb(255, 255, 251, 235));
    private static readonly SolidColorBrush DraftBadgeBorder = new(Color.FromArgb(255, 252, 211, 77));
    private static readonly SolidColorBrush DraftBadgeFg = new(Color.FromArgb(255, 180, 83, 9));

    private static readonly SolidColorBrush ArchiveBadgeBg = new(Color.FromArgb(255, 241, 245, 249));
    private static readonly SolidColorBrush ArchiveBadgeBorder = new(Color.FromArgb(255, 203, 213, 225));
    private static readonly SolidColorBrush ArchiveBadgeFg = new(Color.FromArgb(255, 71, 85, 105));

    public RepairOrdersPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<RepairOrdersViewModel>();
        InitializeComponent();

        ViewModel.EditorStateChanged += UpdateEditorLayoutState;
        AssigneeAutoSuggestBox.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(AssigneeAutoSuggestBox_PointerPressed),
            handledEventsToo: true);
        EquipmentAutoSuggestBox.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(EquipmentAutoSuggestBox_PointerPressed),
            handledEventsToo: true);
        UpdateSegmentButtonStyles();
        UpdateEditorLayoutState();
    }

    public RepairOrdersViewModel ViewModel { get; }

    #region Обробники списку відомостей

    private async void ActiveSegmentButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ShowActiveCommand.ExecuteAsync(null);
        UpdateSegmentButtonStyles();
    }

    private async void ClosedSegmentButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ShowClosedCommand.ExecuteAsync(null);
        UpdateSegmentButtonStyles();
    }

    private async void ArchiveSegmentButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ShowArchiveCommand.ExecuteAsync(null);
        UpdateSegmentButtonStyles();
    }

    private void UpdateSegmentButtonStyles()
    {
        ApplySegmentStyle(ActiveSegmentButton, ViewModel.ShowActiveOrders);
        ApplySegmentStyle(ClosedSegmentButton, ViewModel.ShowClosedOrders);
        ApplySegmentStyle(ArchiveSegmentButton, ViewModel.ShowArchiveOrders);
    }

    private static void ApplySegmentStyle(Button button, bool isSelected)
    {
        button.Background = isSelected ? SegmentActiveBg : SegmentInactiveBg;
        button.Foreground = isSelected ? SegmentActiveFg : SegmentInactiveFg;
        button.FontWeight = isSelected
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private async void ArchiveOrdersButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new ArchiveOrdersDialog(ViewModel.ArchiveService)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        var choice = await dialog.ShowAsync();
        if (choice != ContentDialogResult.Primary || dialog.MatchedCount == 0)
        {
            return;
        }

        var range = dialog.SelectedRange;

        if (!dialog.IsExportAndPurgeSelected)
        {
            var moveResult = await ViewModel.ArchiveService.MoveToArchiveAsync(range);
            if (moveResult.IsFailure)
            {
                ViewModel.WindowService.ShowNotification(moveResult.Error!.Message, InfoBarSeverity.Error);
                return;
            }

            ViewModel.WindowService.ShowNotification(
                $"Перенесено у вкладку «Архів» відомостей: {moveResult.Value.MovedCount}.",
                InfoBarSeverity.Success);
            await ViewModel.RefreshListAsync();
            return;
        }

        var suggestedName = $"Архів_відомостей_{DateTime.Now:yyyy-MM-dd}";
        var filePath = await ViewModel.WindowService.PickSaveFileAsync(
            suggestedName,
            "Файл архіву відомостей (JSON)",
            ".json");

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var purgeResult = await ViewModel.ArchiveService.ExportAndPurgeAsync(range, filePath);
        if (purgeResult.IsFailure)
        {
            ViewModel.WindowService.ShowNotification(purgeResult.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        ViewModel.WindowService.ShowNotification(
            $"Вивантажено у файл та очищено з БД відомостей: {purgeResult.Value.ExportedOrdersCount} " +
            $"(позицій: {purgeResult.Value.ExportedItemsCount}). Захисну копію БД створено.",
            InfoBarSeverity.Success);
        await ViewModel.RefreshListAsync();
    }

    private async void LoadArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var filePath = await ViewModel.WindowService.PickOpenFileAsync(".json");
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var previewResult = await ViewModel.ArchiveService.PreviewArchiveImportAsync(filePath);
        if (previewResult.IsFailure)
        {
            ViewModel.WindowService.ShowNotification(previewResult.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        var dialog = new ImportArchiveDialog(previewResult.Value)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var importResult = await ViewModel.ArchiveService.ImportArchiveAsync(filePath);
        if (importResult.IsFailure)
        {
            ViewModel.WindowService.ShowNotification(importResult.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        var summary = importResult.Value;
        var extra = summary.SkippedDuplicatesCount > 0
            ? $" Пропущено дублікатів: {summary.SkippedDuplicatesCount}."
            : string.Empty;

        ViewModel.WindowService.ShowNotification(
            $"Завантажено в архів відомостей: {summary.ImportedOrdersCount}.{extra}",
            InfoBarSeverity.Success);
        await ViewModel.RefreshListAsync();
    }

    private async void UnarchiveRowButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderListRowViewModel row })
        {
            await ViewModel.UnarchiveOrderAsync(row.Id, row.OrderNumber);
        }
    }

    private async void UnarchiveCurrentOrderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.EditingOrderId is int orderId)
        {
            await ViewModel.UnarchiveOrderAsync(orderId, ViewModel.OrderNumber);
        }
    }

    private async void CreateOrderButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.OpenNewOrderAsync();
    }

    private async void ExpandOrderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderListRowViewModel row })
        {
            await ViewModel.ToggleExpandRowAsync(row);
        }
    }

    private async void ViewOrderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderListRowViewModel row })
        {
            await ViewModel.OpenOrderAsync(row.Id, readOnly: true);
        }
    }

    private async void EditOrderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderListRowViewModel row })
        {
            await ViewModel.OpenOrderAsync(row.Id, readOnly: false);
        }
    }

    private async void SwitchToEditModeButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.SwitchToEditModeAsync();
    }

    private async void BackToListButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsDraftState
            && (ViewModel.HasUnsavedChanges || ViewModel.AllEditorLines.Count > 0)
            && ViewModel.WindowService.XamlRoot is not null)
        {
            var dialog = new ContentDialog
            {
                Title = "Незбережені зміни",
                Content = "Чернетка містить незбережені зміни. Зберегти відомість перед поверненням до списку?",
                PrimaryButtonText = "Зберегти",
                SecondaryButtonText = "Вийти без збереження",
                CloseButtonText = "Залишитись",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = ViewModel.WindowService.XamlRoot
            };
            dialog.Resources["ContentDialogMaxWidth"] = 620d;

            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None)
            {
                return;
            }

            if (choice == ContentDialogResult.Primary)
            {
                var saved = await ViewModel.SaveDraftAsync(showSuccessToast: true);
                if (saved.IsFailure)
                {
                    return;
                }
            }
        }

        await ViewModel.CloseEditorAndReturnAsync();
    }

    private async void DeleteOrderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepairOrderListRowViewModel row }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "Видалення відомості",
            Content = $"Видалити активну ремонтну відомість № {row.OrderNumber}? Цю дію не можна скасувати.",
            PrimaryButtonText = "Видалити",
            CloseButtonText = "Скасувати",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteOrderAsync(row);
        }
    }

    #endregion

    #region Редактор: макет, збереження, закриття та експорт

    private void UpdateEditorLayoutState()
    {
        if (!ViewModel.IsEditable)
        {
            LeftPaneColumn.Width = new GridLength(1, GridUnitType.Star);
            RightPaneColumn.Width = new GridLength(0);
        }
        else
        {
            LeftPaneColumn.Width = new GridLength(62, GridUnitType.Star);
            RightPaneColumn.Width = new GridLength(38, GridUnitType.Star);
        }

        if (ViewModel.IsClosed && ViewModel.IsOrderArchived)
        {
            EditorStatusBadge.Background = ArchiveBadgeBg;
            EditorStatusBadge.BorderBrush = ArchiveBadgeBorder;
            EditorStatusText.Foreground = ArchiveBadgeFg;
        }
        else if (ViewModel.IsClosed)
        {
            EditorStatusBadge.Background = ClosedBadgeBg;
            EditorStatusBadge.BorderBrush = ClosedBadgeBorder;
            EditorStatusText.Foreground = ClosedBadgeFg;
        }
        else if (ViewModel.IsDraftState)
        {
            EditorStatusBadge.Background = DraftBadgeBg;
            EditorStatusBadge.BorderBrush = DraftBadgeBorder;
            EditorStatusText.Foreground = DraftBadgeFg;
        }
        else
        {
            EditorStatusBadge.Background = ActiveBadgeBg;
            EditorStatusBadge.BorderBrush = ActiveBadgeBorder;
            EditorStatusText.Foreground = ActiveBadgeFg;
        }

        UpdateNotesBoxMode();
    }

    private void UpdateNotesBoxMode()
    {
        if (NotesEditTextBox is null)
        {
            return;
        }

        if (ViewModel.IsNotesExpanded)
        {
            NotesEditTextBox.AcceptsReturn = true;
            NotesEditTextBox.TextWrapping = TextWrapping.Wrap;
            NotesEditTextBox.Height = 104;
            ScrollViewer.SetVerticalScrollBarVisibility(NotesEditTextBox, ScrollBarVisibility.Auto);
        }
        else
        {
            NotesEditTextBox.AcceptsReturn = false;
            NotesEditTextBox.TextWrapping = TextWrapping.NoWrap;
            NotesEditTextBox.Height = 32;
            ScrollViewer.SetVerticalScrollBarVisibility(NotesEditTextBox, ScrollBarVisibility.Disabled);
        }
    }

    private void AssigneeAutoSuggestBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && ViewModel.IsEditable)
        {
            ShowSuggestions(box, ViewModel.GetAssigneeSuggestions(box.Text));
        }
    }

    private void AssigneeAutoSuggestBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && ViewModel.IsEditable && !box.IsSuggestionListOpen)
        {
            ShowSuggestions(box, ViewModel.GetAssigneeSuggestions(box.Text));
        }
    }

    private void AssigneeAutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && ViewModel.IsEditable)
        {
            ShowSuggestions(sender, ViewModel.GetAssigneeSuggestions(sender.Text));
        }
    }

    private void AssigneeAutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string selected)
        {
            sender.Text = selected;
            ViewModel.AssigneeText = selected;
        }
    }

    private void AssigneeAutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is string chosen)
        {
            sender.Text = chosen;
            ViewModel.AssigneeText = chosen;
        }

        sender.IsSuggestionListOpen = false;
    }

    private void EquipmentAutoSuggestBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && ViewModel.IsEditable)
        {
            ShowSuggestions(box, ViewModel.GetEquipmentSuggestions(box.Text));
        }
    }

    private void EquipmentAutoSuggestBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && ViewModel.IsEditable && !box.IsSuggestionListOpen)
        {
            ShowSuggestions(box, ViewModel.GetEquipmentSuggestions(box.Text));
        }
    }

    private void EquipmentAutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && ViewModel.IsEditable)
        {
            ShowSuggestions(sender, ViewModel.GetEquipmentSuggestions(sender.Text));
        }
    }

    private void EquipmentAutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string selected)
        {
            sender.Text = selected;
            ViewModel.EquipmentText = selected;
        }
    }

    private void EquipmentAutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is string chosen)
        {
            sender.Text = chosen;
            ViewModel.EquipmentText = chosen;
        }

        sender.IsSuggestionListOpen = false;
    }

    private static void ShowSuggestions(AutoSuggestBox box, IReadOnlyList<string> suggestions)
    {
        box.ItemsSource = suggestions;
        box.IsSuggestionListOpen = suggestions.Count > 0;
    }

    private async void SaveDraftButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.SaveDraftAsync(showSuccessToast: true);
    }

    private async void ExportOrderPdf_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ExportCurrentOrderPdfAsync();
    }

    private async void ExportOrderExcel_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ExportCurrentOrderExcelAsync();
    }

    private async void PrintOrderPdf_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.PrintCurrentOrderAsync();
    }

    private async void CloseOrderPrimary_Click(SplitButton sender, SplitButtonClickEventArgs args)
    {
        await ExecuteCloseWithShortageDialogAsync(PostCloseAction.None);
    }

    private async void CloseOrderOnly_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteCloseWithShortageDialogAsync(PostCloseAction.None);
    }

    private async void CloseOrderPdf_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteCloseWithShortageDialogAsync(PostCloseAction.ExportPdf);
    }

    private async void CloseOrderExcel_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteCloseWithShortageDialogAsync(PostCloseAction.ExportExcel);
    }

    private async void CloseOrderPrint_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteCloseWithShortageDialogAsync(PostCloseAction.Print);
    }

    private async Task ExecuteCloseWithShortageDialogAsync(PostCloseAction postAction)
    {
        var result = await ViewModel.CloseAndPostAsync(postAction);
        if (result.IsFailure
            && result.Error is { Code: ErrorCode.InsufficientStock, Shortages: { Count: > 0 } shortages }
            && ViewModel.WindowService.XamlRoot is not null)
        {
            await ShowShortageDialogAsync(shortages);
        }
    }

    private async Task ShowShortageDialogAsync(IReadOnlyList<StockShortageItem> shortages)
    {
        var uk = CultureInfo.GetCultureInfo("uk-UA");
        var stack = new StackPanel { Spacing = 8, Width = 460 };

        stack.Children.Add(new TextBlock
        {
            Text = "Проведення відомості скасовано: на складі недостатньо залишків за наступними позиціями:",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        });

        var listBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 254, 202, 202)),
            Background = new SolidColorBrush(Color.FromArgb(255, 254, 242, 242)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 8, 10, 8)
        };

        var itemsStack = new StackPanel { Spacing = 6 };
        foreach (var s in shortages)
        {
            itemsStack.Children.Add(new TextBlock
            {
                Text =
                    $"• {s.MaterialName}: потрібно {s.RequiredQuantity.ToString("0.####", uk)} {s.UnitShortName}, " +
                    $"в наявності {s.AvailableQuantity.ToString("0.####", uk)} {s.UnitShortName} " +
                    $"(нестача: {s.DeficitQuantity.ToString("0.####", uk)} {s.UnitShortName})",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 185, 28, 28))
            });
        }

        listBorder.Child = itemsStack;
        stack.Children.Add(listBorder);

        var dialog = new ContentDialog
        {
            Title = "Недостатньо матеріалів на складі",
            Content = stack,
            CloseButtonText = "Зрозуміло",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        await dialog.ShowAsync();
    }

    #endregion

    #region Позиції відомості та підбір матеріалів

    private async void PickerAddMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StockPickerMaterialViewModel pickerItem })
        {
            await ViewModel.AddMaterialToOrderAsync(pickerItem);
        }
    }

    private async void EditorLineRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderEditorLineViewModel line })
        {
            await ViewModel.RemoveOrderLineAsync(line);
        }
    }

    private async void EditorLineIncrement_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderEditorLineViewModel line })
        {
            await ViewModel.IncrementLineAsync(line);
        }
    }

    private async void EditorLineDecrement_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepairOrderEditorLineViewModel line })
        {
            await ViewModel.DecrementLineAsync(line);
        }
    }

    private async void EditorLineUnit_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.RemovedItems.Count == 0)
        {
            return;
        }

        if (sender is not ComboBox { DataContext: RepairOrderEditorLineViewModel line } comboBox)
        {
            return;
        }

        if (comboBox.SelectedItem is not MeasurementUnitDto selectedUnit || selectedUnit.Id == line.UnitId)
        {
            return;
        }

        await ViewModel.ChangeLineUnitAsync(line, selectedUnit);
    }

    private void EditorLineQuantity_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        if (sender.DataContext is not RepairOrderEditorLineViewModel line)
        {
            return;
        }

        var text = args.NewText;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var allowDecimal = line.UnitDecimalPlaces > 0;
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

    private async void EditorLineQuantity_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: RepairOrderEditorLineViewModel line } textBox)
        {
            return;
        }

        if (string.Equals(textBox.Text, line.QuantityText, StringComparison.Ordinal))
        {
            return;
        }

        textBox.Text = await ViewModel.CommitLineQuantityAsync(line, textBox.Text);
    }

    private async void EditorLineQuantity_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: RepairOrderEditorLineViewModel line } textBox)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            textBox.Text = await ViewModel.CommitLineQuantityAsync(line, textBox.Text);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            textBox.Text = line.QuantityText;
            e.Handled = true;
        }
    }

    #endregion
}

