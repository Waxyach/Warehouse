using System;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Services;
using Warehouse.ViewModels;
using Windows.Graphics;
using Windows.UI;

namespace Warehouse;

public sealed partial class MainWindow : Window
{
    private readonly StockViewModel _stockViewModel;
    private readonly RepairOrdersViewModel _repairOrdersViewModel;
    private readonly StatisticsViewModel _statisticsViewModel;
    private readonly DictionariesViewModel _dictionariesViewModel;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly IBackupService _backupService;
    private readonly ISettingsService _settingsService;
    private readonly IWindowService _windowService;
    private bool _isClosingAfterBackup;

    public MainWindow(
        MainWindowViewModel viewModel,
        StockViewModel stockViewModel,
        RepairOrdersViewModel repairOrdersViewModel,
        StatisticsViewModel statisticsViewModel,
        DictionariesViewModel dictionariesViewModel,
        SettingsViewModel settingsViewModel,
        IBackupService backupService,
        ISettingsService settingsService,
        IWindowService windowService)
    {
        ViewModel = viewModel;
        _stockViewModel = stockViewModel;
        _repairOrdersViewModel = repairOrdersViewModel;
        _statisticsViewModel = statisticsViewModel;
        _dictionariesViewModel = dictionariesViewModel;
        _settingsViewModel = settingsViewModel;
        _backupService = backupService;
        _settingsService = settingsService;
        _windowService = windowService;

        InitializeComponent();

        ConfigureWindowIcon();
        ConfigureWindowSizing();
        ConfigureCustomTitleBar();
        HookAppWindowClosing();

        ViewModel.TabChanged += OnTabChanged;
        UpdateTabVisualStates(ViewModel.SelectedTab);

        RootGrid.Loaded += OnRootGridLoaded;
        SizeChanged += OnWindowSizeChanged;
    }

    public MainWindowViewModel ViewModel { get; }

    private async void OnRootGridLoaded(object sender, RoutedEventArgs e)
    {
        UpdateTitleBarCaptionInsets();
        await _stockViewModel.InitializeAsync();

        try
        {
            var autoBackupResult = await _backupService.RunAutoBackupIfDueAsync(AutoBackupMode.OnStartup);
            if (autoBackupResult.IsSuccess && autoBackupResult.Value is not null)
            {
                _windowService.ShowNotification(
                    "Створено автоматичну резервну копію бази даних.",
                    InfoBarSeverity.Informational);
            }
        }
        catch
        {
            // Помилка автобекапу не повинна блокувати запуск програми.
        }
    }

    private void HookAppWindowClosing()
    {
        try
        {
            AppWindow.Closing += OnAppWindowClosing;
        }
        catch
        {
            // Ігноруємо на Windows 10 1809, якщо AppWindow.Closing недоступний.
        }
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isClosingAfterBackup || _settingsService.Current.AutoBackupMode != AutoBackupMode.OnExit)
        {
            return;
        }

        args.Cancel = true;
        _isClosingAfterBackup = true;

        try
        {
            await _backupService.RunAutoBackupIfDueAsync(AutoBackupMode.OnExit);
        }
        catch
        {
            // Не блокуємо закриття програми, якщо не вдалося записати бекап.
        }

        Close();
    }

    private void OnWindowSizeChanged(object sender, WindowSizeChangedEventArgs args)
    {
        UpdateTitleBarCaptionInsets();
    }

    private void ConfigureWindowIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch
        {
            // Ігноруємо помилку встановлення іконки в обмежених середовищах.
        }
    }

    private void ConfigureWindowSizing()
    {
        try
        {
            var appWindow = AppWindow;
            var displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            var workArea = displayArea.WorkArea;

            var targetWidth = Math.Min(1400, Math.Max(1280, workArea.Width - 60));
            var targetHeight = Math.Min(840, Math.Max(720, workArea.Height - 60));
            var x = workArea.X + Math.Max(0, (workArea.Width - targetWidth) / 2);
            var y = workArea.Y + Math.Max(0, (workArea.Height - targetHeight) / 2);

            appWindow.MoveAndResize(new RectInt32(x, y, targetWidth, targetHeight));
        }
        catch
        {
            // Залишаємо стандартні розміри вікна, якщо API недоступне (наприклад, на Windows 10 1809).
        }
    }

    private void ConfigureCustomTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            RightCaptionInsetColumn.Width = new GridLength(0);
            return;
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragArea);

        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = Color.FromArgb(255, 31, 41, 55);
        titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 107, 114, 128);
        titleBar.ButtonHoverBackgroundColor = Color.FromArgb(255, 229, 231, 235);
        titleBar.ButtonHoverForegroundColor = Color.FromArgb(255, 17, 24, 39);
        titleBar.ButtonPressedBackgroundColor = Color.FromArgb(255, 209, 213, 219);
        titleBar.ButtonPressedForegroundColor = Color.FromArgb(255, 17, 24, 39);
    }

    private void UpdateTitleBarCaptionInsets()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported() || RootGrid.XamlRoot is null)
        {
            return;
        }

        var scale = RootGrid.XamlRoot.RasterizationScale;
        if (scale <= 0)
        {
            return;
        }

        var rightInsetDip = AppWindow.TitleBar.RightInset / scale;
        if (rightInsetDip > 0)
        {
            RightCaptionInsetColumn.Width = new GridLength(rightInsetDip);
        }
    }

    private async void OnTabChanged(AppTab tab)
    {
        UpdateTabVisualStates(tab);

        if (tab == AppTab.Stock)
        {
            await _stockViewModel.RefreshAsync();
        }
        else if (tab == AppTab.RepairOrders)
        {
            await _repairOrdersViewModel.RefreshActiveViewAsync();
        }
        else if (tab == AppTab.Statistics)
        {
            await _statisticsViewModel.RefreshAsync();
        }
        else if (tab == AppTab.Dictionaries)
        {
            await _dictionariesViewModel.RefreshAsync();
        }
        else if (tab == AppTab.Settings)
        {
            await _settingsViewModel.RefreshAsync();
        }
    }

    private void UpdateTabVisualStates(AppTab activeTab)
    {
        var activeStyle = (Style)Application.Current.Resources["ActiveTitleBarTabButtonStyle"];
        var inactiveStyle = (Style)Application.Current.Resources["TitleBarTabButtonStyle"];

        StockTabButton.Style = activeTab == AppTab.Stock ? activeStyle : inactiveStyle;
        RepairOrdersTabButton.Style = activeTab == AppTab.RepairOrders ? activeStyle : inactiveStyle;
        StatisticsTabButton.Style = activeTab == AppTab.Statistics ? activeStyle : inactiveStyle;
        DictionariesTabButton.Style = activeTab == AppTab.Dictionaries ? activeStyle : inactiveStyle;
        SettingsTabButton.Style = activeTab == AppTab.Settings ? activeStyle : inactiveStyle;

        StockPageView.Visibility = activeTab == AppTab.Stock ? Visibility.Visible : Visibility.Collapsed;
        RepairOrdersPageView.Visibility = activeTab == AppTab.RepairOrders ? Visibility.Visible : Visibility.Collapsed;
        StatisticsPageView.Visibility = activeTab == AppTab.Statistics ? Visibility.Visible : Visibility.Collapsed;
        DictionariesPageView.Visibility = activeTab == AppTab.Dictionaries ? Visibility.Visible : Visibility.Collapsed;
        SettingsPageView.Visibility = activeTab == AppTab.Settings ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StockTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectTabCommand.Execute(AppTab.Stock);

    private void RepairOrdersTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectTabCommand.Execute(AppTab.RepairOrders);

    private void StatisticsTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectTabCommand.Execute(AppTab.Statistics);

    private void DictionariesTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectTabCommand.Execute(AppTab.Dictionaries);

    private void SettingsTabButton_Click(object sender, RoutedEventArgs e) => ViewModel.SelectTabCommand.Execute(AppTab.Settings);
}
