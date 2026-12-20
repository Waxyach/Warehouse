using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Services;

namespace Warehouse.ViewModels;

public enum AppTab
{
    Stock = 0,
    RepairOrders = 1,
    Statistics = 2,
    Dictionaries = 3,
    Settings = 4
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IWindowService _windowService;
    private DispatcherQueueTimer? _hideTimer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStockSelected))]
    [NotifyPropertyChangedFor(nameof(IsRepairOrdersSelected))]
    [NotifyPropertyChangedFor(nameof(IsStatisticsSelected))]
    [NotifyPropertyChangedFor(nameof(IsDictionariesSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    private AppTab _selectedTab = AppTab.Stock;

    [ObservableProperty]
    private bool _isNotificationOpen;

    [ObservableProperty]
    private string _notificationMessage = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity _notificationSeverity = InfoBarSeverity.Informational;

    public MainWindowViewModel(IWindowService windowService)
    {
        _windowService = windowService;
        _windowService.NotificationRequested += OnNotificationRequested;
    }

    public bool IsStockSelected => SelectedTab == AppTab.Stock;

    public bool IsRepairOrdersSelected => SelectedTab == AppTab.RepairOrders;

    public bool IsStatisticsSelected => SelectedTab == AppTab.Statistics;

    public bool IsDictionariesSelected => SelectedTab == AppTab.Dictionaries;

    public bool IsSettingsSelected => SelectedTab == AppTab.Settings;

    public event Action<AppTab>? TabChanged;

    [RelayCommand]
    private void SelectTab(AppTab tab)
    {
        if (SelectedTab == tab)
        {
            return;
        }

        SelectedTab = tab;
        TabChanged?.Invoke(tab);
    }

    private void OnNotificationRequested(string message, InfoBarSeverity severity)
    {
        NotificationMessage = message;
        NotificationSeverity = severity;
        IsNotificationOpen = true;

        if (_windowService.DispatcherQueue is not { } dq)
        {
            return;
        }

        _hideTimer?.Stop();
        if (severity != InfoBarSeverity.Error)
        {
            _hideTimer ??= dq.CreateTimer();
            _hideTimer.Interval = TimeSpan.FromSeconds(4);
            _hideTimer.IsRepeating = false;
            _hideTimer.Tick -= OnHideTimerTick;
            _hideTimer.Tick += OnHideTimerTick;
            _hideTimer.Start();
        }
    }

    private void OnHideTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        IsNotificationOpen = false;
    }
}

