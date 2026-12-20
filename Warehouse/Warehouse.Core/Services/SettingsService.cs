using System.Text.Json;
using System.Text.Json.Serialization;
using Warehouse.Core.Contracts.Settings;
using Warehouse.Core.Data;

namespace Warehouse.Core.Services;

public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _sync = new(1, 1);
    private AppSettings _current;

    public SettingsService(WarehouseDatabaseOptions dbOptions)
    {
        var baseDir = Path.GetDirectoryName(dbOptions.DatabasePath);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Warehouse");
        }

        SettingsFilePath = Path.Combine(baseDir, "settings.json");
        _current = LoadFromDiskOrDefaults();
    }

    public AppSettings Current => _current;

    public string SettingsFilePath { get; }

    public event EventHandler<AppSettings>? SettingsChanged;

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _sync.WaitAsync(cancellationToken);
        try
        {
            _current = await LoadFromDiskOrDefaultsAsync(cancellationToken);
            return _current;
        }
        finally
        {
            _sync.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var sanitized = Sanitize(settings);

        await _sync.WaitAsync(cancellationToken);
        try
        {
            await WriteToDiskAsync(sanitized, cancellationToken);
            _current = sanitized;
        }
        finally
        {
            _sync.Release();
        }

        SettingsChanged?.Invoke(this, sanitized);
    }

    public async Task<AppSettings> ResetToDefaultsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = AppSettings.CreateDefaults();
        await SaveAsync(defaults, cancellationToken);
        return defaults;
    }

    private AppSettings LoadFromDiskOrDefaults()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return AppSettings.CreateDefaults();
            }

            var json = File.ReadAllText(SettingsFilePath);
            var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return parsed is null ? AppSettings.CreateDefaults() : Sanitize(parsed);
        }
        catch
        {
            return AppSettings.CreateDefaults();
        }
    }

    private async Task<AppSettings> LoadFromDiskOrDefaultsAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return AppSettings.CreateDefaults();
            }

            var json = await File.ReadAllTextAsync(SettingsFilePath, cancellationToken);
            var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return parsed is null ? AppSettings.CreateDefaults() : Sanitize(parsed);
        }
        catch
        {
            return AppSettings.CreateDefaults();
        }
    }

    private async Task WriteToDiskAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var tempPath = $"{SettingsFilePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await File.WriteAllTextAsync(tempPath, json, cancellationToken);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tempPath);
            await File.WriteAllTextAsync(SettingsFilePath, json, cancellationToken);
        }
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ігноруємо помилки прибирання тимчасового файлу
        }
    }

    private static AppSettings Sanitize(AppSettings raw)
    {
        var backupDir = string.IsNullOrWhiteSpace(raw.BackupDirectory)
            ? AppSettings.DefaultBackupDirectoryPath
            : raw.BackupDirectory.Trim();

        var exportDir = string.IsNullOrWhiteSpace(raw.DefaultExportDirectory)
            ? string.Empty
            : raw.DefaultExportDirectory.Trim();

        var prefix = (raw.RepairOrderNumberPrefix ?? string.Empty).Trim();
        if (prefix.Length > 10)
        {
            prefix = prefix[..10];
        }

        if (string.IsNullOrWhiteSpace(prefix))
        {
            prefix = "РВ";
        }

        var autoBackupMode = Enum.IsDefined(raw.AutoBackupMode)
            ? raw.AutoBackupMode
            : AutoBackupMode.OnStartup;

        var defaultPeriod = Enum.IsDefined(raw.DefaultStatisticsPeriod)
            ? raw.DefaultStatisticsPeriod
            : DefaultAnalyticsPeriod.Month;

        return new AppSettings(
            BackupDirectory: backupDir,
            AutoBackupMode: autoBackupMode,
            AutoBackupIntervalDays: Math.Clamp(raw.AutoBackupIntervalDays, 1, 90),
            MaxBackupCount: Math.Clamp(raw.MaxBackupCount, 1, 100),
            LastAutoBackupAt: raw.LastAutoBackupAt,
            DefaultExportDirectory: exportDir,
            AutoOpenExportedFiles: raw.AutoOpenExportedFiles,
            RepairOrderNumberPrefix: prefix,
            UndoStackDepth: Math.Clamp(raw.UndoStackDepth, 5, 200),
            CollapseCategoriesOnStartup: raw.CollapseCategoriesOnStartup,
            DefaultStatisticsPeriod: defaultPeriod,
            DefaultStatisticsCompareWithPrevious: raw.DefaultStatisticsCompareWithPrevious);
    }
}

