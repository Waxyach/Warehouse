using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Warehouse.Core.Contracts.Backup;
using Warehouse.Core.Contracts.Import;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Data;
using Warehouse.Services;

namespace Warehouse.ViewModels;

public sealed record AutoBackupModeOption(AutoBackupMode Mode, string Label)
{
    public override string ToString() => Label;
}

public sealed record DefaultPeriodOption(DefaultAnalyticsPeriod Period, string Label)
{
    public override string ToString() => Label;
}

public sealed class BackupFileRowViewModel
{
    private static readonly CultureInfo UkCulture = CultureInfo.GetCultureInfo("uk-UA");

    public BackupFileRowViewModel(LocalBackupFileDto dto, DateTime now)
    {
        FilePath = dto.FilePath;
        FileName = dto.FileName;
        CreatedAt = dto.CreatedAt;
        SizeBytes = dto.SizeBytes;
        IsSafetyBackup = dto.IsSafetyBackup;

        CreatedAtText = dto.CreatedAt.ToString("dd.MM.yyyy HH:mm", UkCulture);
        RelativeTimeText = FormatRelativeTime(dto.CreatedAt, now);
        SizeText = FormatFileSize(dto.SizeBytes);

        SummaryText = dto.MaterialsCount.HasValue && dto.RepairOrdersCount.HasValue
            ? $"{dto.MaterialsCount.Value} мат. • {dto.RepairOrdersCount.Value} від."
            : "ZIP-архів";
    }

    public string FilePath { get; }

    public string FileName { get; }

    public DateTime CreatedAt { get; }

    public long SizeBytes { get; }

    public bool IsSafetyBackup { get; }

    public string CreatedAtText { get; }

    public string RelativeTimeText { get; }

    public string SizeText { get; }

    public string SummaryText { get; }

    public static string FormatRelativeTime(DateTime timestamp, DateTime now)
    {
        var diff = now - timestamp;
        if (diff.TotalSeconds < 0)
        {
            return timestamp.ToString("dd.MM.yyyy HH:mm", UkCulture);
        }

        if (diff.TotalMinutes < 1)
        {
            return "Щойно";
        }

        if (diff.TotalMinutes < 60)
        {
            return $"{(int)diff.TotalMinutes} хв. тому";
        }

        if (diff.TotalHours < 6)
        {
            return $"{(int)diff.TotalHours} год. тому";
        }

        if (timestamp.Date == now.Date)
        {
            return $"Сьогодні о {timestamp:HH:mm}";
        }

        if (timestamp.Date == now.Date.AddDays(-1))
        {
            return $"Вчора о {timestamp:HH:mm}";
        }

        if (diff.TotalDays < 7)
        {
            return $"{(int)Math.Floor(diff.TotalDays)} дн. тому";
        }

        return timestamp.ToString("dd.MM.yyyy", UkCulture);
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} Б";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{(bytes / 1024.0).ToString("0.0", UkCulture)} КБ";
        }

        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.00", UkCulture)} МБ";
    }
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IBackupService _backupService;
    private readonly IExcelImportService _excelImportService;
    private readonly IWindowService _windowService;
    private readonly WarehouseDatabaseOptions _dbOptions;
    private readonly StockViewModel _stockViewModel;
    private readonly RepairOrdersViewModel _repairOrdersViewModel;
    private readonly StatisticsViewModel _statisticsViewModel;
    private readonly DictionariesViewModel _dictionariesViewModel;

    [ObservableProperty]
    public partial string BackupDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStartupIntervalVisible))]
    public partial AutoBackupModeOption? SelectedAutoBackupMode { get; set; }

    [ObservableProperty]
    public partial double AutoBackupIntervalDays { get; set; } = 1;

    [ObservableProperty]
    public partial double MaxBackupCount { get; set; } = 10;

    [ObservableProperty]
    public partial string LastAutoBackupText { get; set; } = "Ще не виконувалось";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDefaultExportDirectory))]
    public partial string DefaultExportDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AutoOpenExportedFiles { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OrderPrefixPreview))]
    public partial string RepairOrderNumberPrefix { get; set; } = "РВ";

    [ObservableProperty]
    public partial double UndoStackDepth { get; set; } = 50;

    [ObservableProperty]
    public partial bool CollapseCategoriesOnStartup { get; set; }

    [ObservableProperty]
    public partial DefaultPeriodOption? SelectedDefaultStatisticsPeriod { get; set; }

    [ObservableProperty]
    public partial bool DefaultStatisticsCompareWithPrevious { get; set; } = true;

    [ObservableProperty]
    public partial bool IsBackupsEmpty { get; set; }

    [ObservableProperty]
    public partial string BackupsCountLabel { get; set; } = "0 копій";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public SettingsViewModel(
        ISettingsService settingsService,
        IBackupService backupService,
        IExcelImportService excelImportService,
        IWindowService windowService,
        WarehouseDatabaseOptions dbOptions,
        StockViewModel stockViewModel,
        RepairOrdersViewModel repairOrdersViewModel,
        StatisticsViewModel statisticsViewModel,
        DictionariesViewModel dictionariesViewModel)
    {
        _settingsService = settingsService;
        _backupService = backupService;
        _excelImportService = excelImportService;
        _windowService = windowService;
        _dbOptions = dbOptions;
        _stockViewModel = stockViewModel;
        _repairOrdersViewModel = repairOrdersViewModel;
        _statisticsViewModel = statisticsViewModel;
        _dictionariesViewModel = dictionariesViewModel;

        AutoBackupModes =
        [
            new AutoBackupModeOption(AutoBackupMode.OnStartup, "При запуску програми"),
            new AutoBackupModeOption(AutoBackupMode.OnExit, "При закритті програми"),
            new AutoBackupModeOption(AutoBackupMode.Disabled, "Вимкнено")
        ];

        DefaultStatisticsPeriods =
        [
            new DefaultPeriodOption(DefaultAnalyticsPeriod.Week, "Тиждень (7 днів)"),
            new DefaultPeriodOption(DefaultAnalyticsPeriod.Month, "Місяць (30 днів)"),
            new DefaultPeriodOption(DefaultAnalyticsPeriod.Quarter, "Квартал (90 днів)")
        ];

        ApplySettingsToForm(_settingsService.Current);
    }

    public IWindowService WindowService => _windowService;

    public IExcelImportService ExcelImportService => _excelImportService;

    public List<AutoBackupModeOption> AutoBackupModes { get; }

    public List<DefaultPeriodOption> DefaultStatisticsPeriods { get; }

    public ObservableCollection<BackupFileRowViewModel> LocalBackups { get; } = [];

    public bool IsStartupIntervalVisible => SelectedAutoBackupMode?.Mode == AutoBackupMode.OnStartup;

    public bool HasDefaultExportDirectory => !string.IsNullOrWhiteSpace(DefaultExportDirectory);

    public string OrderPrefixPreview
    {
        get
        {
            var prefix = string.IsNullOrWhiteSpace(RepairOrderNumberPrefix) ? "РВ" : RepairOrderNumberPrefix.Trim();
            return $"Приклад номера: {prefix}-{DateTime.Now.Year}-0001";
        }
    }

    public string DatabasePathDisplay => _dbOptions.DatabasePath;

    public async Task RefreshAsync()
    {
        var current = await _settingsService.LoadAsync();
        ApplySettingsToForm(current);
        await RefreshBackupsAsync();
    }

    [RelayCommand]
    public async Task RefreshBackupsAsync()
    {
        var list = await _backupService.ListBackupsAsync(BackupDirectory);
        var now = DateTime.Now;

        LocalBackups.Clear();
        foreach (var dto in list)
        {
            LocalBackups.Add(new BackupFileRowViewModel(dto, now));
        }

        IsBackupsEmpty = LocalBackups.Count == 0;
        BackupsCountLabel = LocalBackups.Count switch
        {
            0 => "Немає копій",
            1 => "1 копія",
            >= 2 and <= 4 => $"{LocalBackups.Count} копії",
            _ => $"{LocalBackups.Count} копій"
        };
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        IsBusy = true;
        try
        {
            var updated = BuildSettingsFromForm();
            await _settingsService.SaveAsync(updated);
            ApplySettingsToForm(_settingsService.Current);
            await RefreshBackupsAsync();
            _windowService.ShowNotification("Налаштування збережено.", InfoBarSeverity.Success);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ResetToDefaultsAsync()
    {
        IsBusy = true;
        try
        {
            var defaults = await _settingsService.ResetToDefaultsAsync();
            ApplySettingsToForm(defaults);
            await RefreshBackupsAsync();
            _windowService.ShowNotification("Налаштування скинуто до значень за замовчуванням.", InfoBarSeverity.Informational);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task BrowseBackupDirectoryAsync()
    {
        var folder = await _windowService.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        BackupDirectory = folder;
        await SaveSettingsAsync();
    }

    [RelayCommand]
    private void OpenBackupDirectory()
    {
        if (string.IsNullOrWhiteSpace(BackupDirectory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(BackupDirectory);
        }
        catch
        {
            // Ігноруємо помилку створення
        }

        if (!_windowService.OpenPathInShell(BackupDirectory))
        {
            _windowService.ShowNotification("Не вдалося відкрити папку резервних копій.", InfoBarSeverity.Warning);
        }
    }

    [RelayCommand]
    private async Task CreateBackupNowAsync()
    {
        IsBusy = true;
        try
        {
            var maxCount = (int)Math.Clamp(Math.Round(MaxBackupCount), 1, 100);
            var result = await _backupService.CreateManagedBackupAsync(
                BackupDirectory,
                filePrefix: "Warehouse_Backup",
                maxBackupsToKeep: maxCount);

            if (result.IsFailure)
            {
                _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
                return;
            }

            var s = result.Value;
            _windowService.ShowNotification(
                $"Резервну копію створено ({s.MaterialsCount} матеріалів, {s.RepairOrdersCount} відомостей).",
                InfoBarSeverity.Success);

            await RefreshBackupsAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RestoreFromBackupAsync(string zipPath)
    {
        IsBusy = true;
        try
        {
            var result = await _backupService.RestoreWithSafetyBackupAsync(zipPath, BackupDirectory);
            if (result.IsFailure)
            {
                _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
                return;
            }

            await RefreshAllAppDataAsync();

            var s = result.Value;
            _windowService.ShowNotification(
                $"Базу даних відновлено ({s.MaterialsCount} матеріалів, {s.RepairOrdersCount} відомостей). Попередній стан збережено у захисній копії.",
                InfoBarSeverity.Success);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RefreshAllAppDataAsync()
    {
        _repairOrdersViewModel.ForceCloseEditorIfOpen();
        await _stockViewModel.RefreshAsync();
        await _repairOrdersViewModel.RefreshActiveViewAsync();
        await _statisticsViewModel.RefreshAsync();
        await _dictionariesViewModel.RefreshAsync();
        await RefreshBackupsAsync();
    }

    public async Task DeleteBackupAsync(BackupFileRowViewModel row)
    {
        var result = await _backupService.DeleteBackupFileAsync(row.FilePath);
        if (result.IsFailure)
        {
            _windowService.ShowNotification(result.Error!.Message, InfoBarSeverity.Error);
            return;
        }

        _windowService.ShowNotification($"Резервну копію «{row.FileName}» видалено.", InfoBarSeverity.Informational);
        await RefreshBackupsAsync();
    }

    [RelayCommand]
    private async Task BrowseExportDirectoryAsync()
    {
        var folder = await _windowService.PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        DefaultExportDirectory = folder;
    }

    [RelayCommand]
    private void ClearExportDirectory()
    {
        DefaultExportDirectory = string.Empty;
    }

    [RelayCommand]
    private void OpenExportDirectory()
    {
        if (string.IsNullOrWhiteSpace(DefaultExportDirectory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(DefaultExportDirectory);
        }
        catch
        {
            // Ігноруємо помилку створення
        }

        if (!_windowService.OpenPathInShell(DefaultExportDirectory))
        {
            _windowService.ShowNotification("Не вдалося відкрити папку експорту.", InfoBarSeverity.Warning);
        }
    }

    [RelayCommand]
    private void OpenDatabaseDirectory()
    {
        var dir = Path.GetDirectoryName(_dbOptions.DatabasePath);
        if (string.IsNullOrWhiteSpace(dir) || !_windowService.OpenPathInShell(dir))
        {
            _windowService.ShowNotification("Не вдалося відкрити папку бази даних.", InfoBarSeverity.Warning);
        }
    }

    private void ApplySettingsToForm(AppSettings cfg)
    {
        BackupDirectory = cfg.BackupDirectory;
        SelectedAutoBackupMode = AutoBackupModes.FirstOrDefault(m => m.Mode == cfg.AutoBackupMode) ?? AutoBackupModes[0];
        AutoBackupIntervalDays = cfg.AutoBackupIntervalDays;
        MaxBackupCount = cfg.MaxBackupCount;
        LastAutoBackupText = cfg.LastAutoBackupAt.HasValue
            ? $"Останній автобекап: {cfg.LastAutoBackupAt.Value:dd.MM.yyyy HH:mm}"
            : "Автобекап ще не виконувався";

        DefaultExportDirectory = cfg.DefaultExportDirectory;
        AutoOpenExportedFiles = cfg.AutoOpenExportedFiles;
        RepairOrderNumberPrefix = cfg.RepairOrderNumberPrefix;
        UndoStackDepth = cfg.UndoStackDepth;
        CollapseCategoriesOnStartup = cfg.CollapseCategoriesOnStartup;
        SelectedDefaultStatisticsPeriod = DefaultStatisticsPeriods.FirstOrDefault(p => p.Period == cfg.DefaultStatisticsPeriod)
            ?? DefaultStatisticsPeriods[1];
        DefaultStatisticsCompareWithPrevious = cfg.DefaultStatisticsCompareWithPrevious;
    }

    private AppSettings BuildSettingsFromForm() => new(
        BackupDirectory: BackupDirectory,
        AutoBackupMode: SelectedAutoBackupMode?.Mode ?? AutoBackupMode.OnStartup,
        AutoBackupIntervalDays: (int)Math.Clamp(double.IsNaN(AutoBackupIntervalDays) ? 1 : Math.Round(AutoBackupIntervalDays), 1, 90),
        MaxBackupCount: (int)Math.Clamp(double.IsNaN(MaxBackupCount) ? 10 : Math.Round(MaxBackupCount), 1, 100),
        LastAutoBackupAt: _settingsService.Current.LastAutoBackupAt,
        DefaultExportDirectory: DefaultExportDirectory,
        AutoOpenExportedFiles: AutoOpenExportedFiles,
        RepairOrderNumberPrefix: RepairOrderNumberPrefix,
        UndoStackDepth: (int)Math.Clamp(double.IsNaN(UndoStackDepth) ? 50 : Math.Round(UndoStackDepth), 5, 200),
        CollapseCategoriesOnStartup: CollapseCategoriesOnStartup,
        DefaultStatisticsPeriod: SelectedDefaultStatisticsPeriod?.Period ?? DefaultAnalyticsPeriod.Month,
        DefaultStatisticsCompareWithPrevious: DefaultStatisticsCompareWithPrevious);
}
