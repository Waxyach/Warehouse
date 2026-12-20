using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Warehouse.ViewModels;
using Warehouse.Views.Dialogs;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;

namespace Warehouse.Views;

public sealed partial class DictionariesPage : UserControl
{
    private static readonly SolidColorBrush ActiveBg = new(Color.FromArgb(255, 31, 41, 55));
    private static readonly SolidColorBrush ActiveFg = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush InactiveBg = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush InactiveFg = new(Color.FromArgb(255, 55, 65, 81));

    private int? _draggedCategoryId;

    public DictionariesPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<DictionariesViewModel>();
        InitializeComponent();

        ViewModel.SubTabChanged += UpdateSubTabStyles;
        UpdateSubTabStyles();
    }

    public DictionariesViewModel ViewModel { get; }

    #region Перемикання вкладок

    private void CategoriesTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectSubTab(DictionarySubTab.Categories);

    private void UnitsTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectSubTab(DictionarySubTab.Units);

    private void EquipmentTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectSubTab(DictionarySubTab.Equipment);

    private void AssigneesTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectSubTab(DictionarySubTab.Assignees);

    private void UpdateSubTabStyles()
    {
        StyleSubTab(CategoriesTabButton, ViewModel.IsCategoriesTab);
        StyleSubTab(UnitsTabButton, ViewModel.IsUnitsTab);
        StyleSubTab(EquipmentTabButton, ViewModel.IsEquipmentTab);
        StyleSubTab(AssigneesTabButton, ViewModel.IsAssigneesTab);
    }

    private static void StyleSubTab(Button button, bool isActive)
    {
        button.Background = isActive ? ActiveBg : InactiveBg;
        button.Foreground = isActive ? ActiveFg : InactiveFg;
        button.FontWeight = isActive
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    #endregion

    #region Категорії та перетягування

    private async void NewCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new CategoryDialog(ViewModel.DictionaryService, existingCategory: null)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Категорію «{dialog.SavedCategoryName}» створено.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void EditCategoryRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionaryCategoryRowViewModel row }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new CategoryDialog(ViewModel.DictionaryService, row.Dto)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Категорію «{dialog.SavedCategoryName}» оновлено.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void MoveCategoryUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionaryCategoryRowViewModel row })
        {
            await ViewModel.MoveCategoryUpAsync(row);
        }
    }

    private async void MoveCategoryDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionaryCategoryRowViewModel row })
        {
            await ViewModel.MoveCategoryDownAsync(row);
        }
    }

    private async void DeleteCategoryRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionaryCategoryRowViewModel row })
        {
            return;
        }

        if (await ConfirmDeleteAsync("Видалення категорії", $"Видалити категорію «{row.Name}»?"))
        {
            await ViewModel.DeleteCategoryAsync(row);
        }
    }

    private void CategoryRow_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(ViewModel.SearchText)
            || sender is not FrameworkElement { DataContext: DictionaryCategoryRowViewModel row })
        {
            args.Cancel = true;
            return;
        }

        _draggedCategoryId = row.Id;
        args.Data.SetText(row.Name);
        args.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void CategoryRow_DragOver(object sender, DragEventArgs e)
    {
        if (_draggedCategoryId is null
            || sender is not FrameworkElement { DataContext: DictionaryCategoryRowViewModel target }
            || target.Id == _draggedCategoryId.Value)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"Перемістити перед «{target.Name}»";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = false;
        target.IsDragOver = true;
    }

    private void CategoryRow_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionaryCategoryRowViewModel row })
        {
            row.IsDragOver = false;
        }
    }

    private async void CategoryRow_Drop(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionaryCategoryRowViewModel target })
        {
            target.IsDragOver = false;
            var draggedId = _draggedCategoryId;
            _draggedCategoryId = null;

            if (draggedId.HasValue)
            {
                await ViewModel.ReorderCategoriesAsync(draggedId.Value, target.Id);
            }
        }
    }

    private void CategoryRow_DropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        _draggedCategoryId = null;
        ViewModel.ClearAllDragIndicators();
    }

    #endregion

    #region Одиниці вимірювання

    private async void NewUnitButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new EditMeasurementUnitDialog(ViewModel.DictionaryService, unit: null, ViewModel.AllUnits)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Одиницю «{dialog.SavedUnitName}» додано.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void EditUnitRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionaryUnitRowViewModel row }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var dialog = new EditMeasurementUnitDialog(ViewModel.DictionaryService, row.Dto, ViewModel.AllUnits)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.WindowService.ShowNotification($"Одиницю «{dialog.UpdatedUnitName}» оновлено.", InfoBarSeverity.Success);
            await ViewModel.RefreshAsync();
        }
    }

    private async void DeleteUnitRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionaryUnitRowViewModel row })
        {
            return;
        }

        if (await ConfirmDeleteAsync("Видалення одиниці вимірювання", $"Видалити одиницю «{row.Name} ({row.ShortName})»?"))
        {
            await ViewModel.DeleteUnitAsync(row);
        }
    }

    #endregion

    #region Техніка та відповідальні

    private void BeginSimpleEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            row.BeginEdit();
        }
    }

    private void CancelSimpleEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            row.CancelEdit();
        }
    }

    private async void NewEquipmentTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await ViewModel.CreateEquipmentCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private async void SaveEquipmentEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            await ViewModel.SaveEquipmentEditAsync(row);
        }
    }

    private async void EquipmentEditTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            await ViewModel.SaveEquipmentEditAsync(row);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            row.CancelEdit();
            e.Handled = true;
        }
    }

    private async void DeleteEquipmentRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            return;
        }

        if (await ConfirmDeleteAsync("Видалення техніки", $"Видалити техніку «{row.Name}»?"))
        {
            await ViewModel.DeleteEquipmentAsync(row);
        }
    }

    private async void NewAssigneeTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await ViewModel.CreateAssigneeCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private async void SaveAssigneeEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            await ViewModel.SaveAssigneeEditAsync(row);
        }
    }

    private async void AssigneeEditTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            await ViewModel.SaveAssigneeEditAsync(row);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            row.CancelEdit();
            e.Handled = true;
        }
    }

    private async void DeleteAssigneeRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DictionarySimpleItemRowViewModel row })
        {
            return;
        }

        if (await ConfirmDeleteAsync("Видалення відповідального", $"Видалити відповідального «{row.Name}»?"))
        {
            await ViewModel.DeleteAssigneeAsync(row);
        }
    }

    #endregion

    #region Підтвердження видалення

    private async Task<bool> ConfirmDeleteAsync(string title, string message)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return false;
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = $"{message} Цю дію не можна скасувати.",
            PrimaryButtonText = "Видалити",
            CloseButtonText = "Скасувати",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    #endregion
}

