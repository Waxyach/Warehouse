using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Import;
using Warehouse.ViewModels;
using Warehouse.Views.Dialogs;

namespace Warehouse.Views;

public sealed partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }

    private async void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "Скидання налаштувань",
            Content = "Повернути всі параметри програми та резервного копіювання до значень за замовчуванням?",
            PrimaryButtonText = "Скинути",
            CloseButtonText = "Скасувати",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ResetToDefaultsAsync();
        }
    }

    private async void RestoreExternalBackup_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var zipPath = await ViewModel.WindowService.PickOpenFileAsync(".zip");
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            return;
        }

        await ConfirmAndRestoreAsync(zipPath, zipPath);
    }

    private async void RestoreBackupRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BackupFileRowViewModel row })
        {
            return;
        }

        await ConfirmAndRestoreAsync(row.FilePath, $"{row.FileName} ({row.CreatedAtText})");
    }

    private async void DeleteBackupRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BackupFileRowViewModel row }
            || ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "Видалення резервної копії",
            Content = $"Видалити файл «{row.FileName}» з диска? Цю дію не можна скасувати.",
            PrimaryButtonText = "Видалити",
            CloseButtonText = "Скасувати",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteBackupAsync(row);
        }
    }

    private async void ImportExcelButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var filePath = await ViewModel.WindowService.PickOpenFileAsync([".xlsx", ".xlsm"]);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var initialOptions = new ExcelImportOptions(
            Mode: ExcelImportMode.ReplaceStock,
            MergeDuplicatesInCategory: false,
            UseAppColorPalette: true);

        var previewResult = await ViewModel.ExcelImportService.PreviewExcelImportAsync(filePath, initialOptions);
        if (previewResult.IsFailure)
        {
            ViewModel.WindowService.ShowNotification(previewResult.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        var dialog = new ExcelImportDialog(ViewModel.ExcelImportService, previewResult.Value)
        {
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.ImportResult is { } imported)
        {
            await ViewModel.RefreshAllAppDataAsync();
            ViewModel.WindowService.ShowNotification(
                $"Імпорт завершено: {imported.CategoriesImported} категорій, {imported.MaterialsImported} матеріалів, {imported.UnitsCreated} нових одиниць.",
                InfoBarSeverity.Success);
        }
    }

    private async System.Threading.Tasks.Task ConfirmAndRestoreAsync(string zipPath, string displayLabel)
    {
        if (ViewModel.WindowService.XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "Відновлення бази даних",
            Content =
                $"Усі поточні дані складу, довідників та відомостей будуть замінені даними з копії:\n\n{displayLabel}\n\n" +
                "Перед відновленням програма автоматично створить захисну копію поточної бази (pre_restore_...). Продовжити?",
            PrimaryButtonText = "Відновити",
            CloseButtonText = "Скасувати",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = ViewModel.WindowService.XamlRoot
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.RestoreFromBackupAsync(zipPath);
        }
    }
}

