using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Warehouse.Core.Data;
using Warehouse.Core.DependencyInjection;
using Warehouse.Services;
using Warehouse.ViewModels;

namespace Warehouse;

public partial class App : Application
{
    private MainWindow? _window;


    public App()
    { 
        InitializeComponent();
        Services = ConfigureServices();
    }

    public static new App Current => (App)Application.Current;

    public IServiceProvider Services { get; }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddWarehouseCore();

        services.AddSingleton<WindowService>();
        services.AddSingleton<IWindowService>(sp => sp.GetRequiredService<WindowService>());

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<StockViewModel>();
        services.AddSingleton<RepairOrdersViewModel>();
        services.AddSingleton<StatisticsViewModel>();
        services.AddSingleton<DictionariesViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)

    {
        var initializer = Services.GetRequiredService<IDatabaseInitializer>();

        await initializer.InitializeAsync(seedSampleData: true);


        _window = Services.GetRequiredService<MainWindow>();
        Services.GetRequiredService<IWindowService>().AttachWindow(_window);
        _window.Activate();
    }
}