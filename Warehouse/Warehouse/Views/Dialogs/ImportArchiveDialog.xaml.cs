using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.RepairOrders;

namespace Warehouse.Views.Dialogs;

public sealed partial class ImportArchiveDialog : ContentDialog
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    public ImportArchiveDialog(ArchiveImportPreviewDto preview)
    {
        InitializeComponent();

        FileNameText.Text = Path.GetFileName(preview.FilePath);
        ExportedAtText.Text = $"Вивантажено: {preview.ExportedAt.ToString("dd.MM.yyyy HH:mm", UkCulture)} • Всього у файлі: {preview.TotalOrdersInFile}";

        NewOrdersText.Text = preview.NewOrdersCount.ToString(UkCulture);
        DuplicateOrdersText.Text = preview.DuplicateOrdersCount.ToString(UkCulture);
        ItemsCountText.Text = preview.TotalItemsInNewOrders.ToString(UkCulture);

        var missingParts = new List<string>();
        if (preview.MissingMaterialsCount > 0)
        {
            missingParts.Add($"матеріалів: {preview.MissingMaterialsCount} (із залишком 0)");
        }

        if (preview.MissingCategoriesCount > 0)
        {
            missingParts.Add($"категорій: {preview.MissingCategoriesCount}");
        }

        if (preview.MissingUnitsCount > 0)
        {
            missingParts.Add($"од. вим.: {preview.MissingUnitsCount}");
        }

        if (preview.MissingEquipmentCount > 0)
        {
            missingParts.Add($"техніки: {preview.MissingEquipmentCount}");
        }

        if (preview.MissingAssigneesCount > 0)
        {
            missingParts.Add($"відповідальних: {preview.MissingAssigneesCount}");
        }

        if (missingParts.Count > 0)
        {
            RecoveryDetailsText.Text = "Буде створено відсутні записи — " + string.Join(", ", missingParts) + ".";
            RecoveryBanner.Visibility = Visibility.Visible;
        }

        IsPrimaryButtonEnabled = preview.NewOrdersCount > 0;
        if (preview.NewOrdersCount == 0)
        {
            PrimaryButtonText = "Немає нових відомостей";
        }
    }
}

