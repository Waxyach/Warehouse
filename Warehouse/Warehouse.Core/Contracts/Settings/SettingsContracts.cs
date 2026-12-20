namespace Warehouse.Core.Contracts.Settings;

public enum AutoBackupMode
{
    Disabled = 0,
    OnStartup = 1,
    OnExit = 2
}

public enum DefaultAnalyticsPeriod
{
    Week = 0,
    Month = 1,
    Quarter = 2
}

public sealed record AppSettings(
    string BackupDirectory,
    AutoBackupMode AutoBackupMode,
    int AutoBackupIntervalDays,
    int MaxBackupCount,
    DateTime? LastAutoBackupAt,
    string DefaultExportDirectory,
    bool AutoOpenExportedFiles,
    string RepairOrderNumberPrefix,
    int UndoStackDepth,
    bool CollapseCategoriesOnStartup,
    DefaultAnalyticsPeriod DefaultStatisticsPeriod,
    bool DefaultStatisticsCompareWithPrevious)
{
    public static string DefaultBackupDirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "Warehouse",
        "Backups");

    public static AppSettings CreateDefaults() => new(
        BackupDirectory: DefaultBackupDirectoryPath,
        AutoBackupMode: AutoBackupMode.OnStartup,
        AutoBackupIntervalDays: 1,
        MaxBackupCount: 10,
        LastAutoBackupAt: null,
        DefaultExportDirectory: string.Empty,
        AutoOpenExportedFiles: false,
        RepairOrderNumberPrefix: "РВ",
        UndoStackDepth: 50,
        CollapseCategoriesOnStartup: false,
        DefaultStatisticsPeriod: DefaultAnalyticsPeriod.Month,
        DefaultStatisticsCompareWithPrevious: true);
}

public interface ISettingsService
{
    AppSettings Current { get; }

    string SettingsFilePath { get; }

    event EventHandler<AppSettings>? SettingsChanged;

    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task<AppSettings> ResetToDefaultsAsync(CancellationToken cancellationToken = default);
}

