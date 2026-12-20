using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.ViewModels;

namespace Warehouse.Views;

public sealed class StockRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? CategoryTemplate { get; set; }

    public DataTemplate? MaterialTemplate { get; set; }

    protected override DataTemplate SelectTemplateCore(object item) =>
        item switch
        {
            StockCategoryRowViewModel => CategoryTemplate!,
            StockMaterialRowViewModel => MaterialTemplate!,
            _ => base.SelectTemplateCore(item)
        };

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}

