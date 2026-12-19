using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Styling;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Location;
using DroidDeviceStudio.Core.Mirroring;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.App.Settings;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>What goes to disk. Unknown or missing values fall back to the defaults.</summary>
internal sealed class AppSettingsData
{
    /// <summary>"en", "de" or null for the Windows display language.</summary>
    public string? Language { get; set; }

    public AppTheme Theme { get; set; }

    public bool ExpertMode { get; set; }

    public MirrorQuality? MirrorQuality { get; set; }

    /// <summary>Last mirror window per device; the key is a hash of the serial number, not the number itself.</summary>
    public Dictionary<string, WindowBounds>? MirrorWindows { get; set; }

    /// <summary>Null: the default under Documents.</summary>
    public string? BackupFolder { get; set; }

    /// <summary>The parts ticked last time; null: all.</summary>
    public List<BackupPart>? BackupParts { get; set; }

    /// <summary>Virtual locations used last, newest first, as "52.516275, 13.377704".</summary>
    public List<string>? RecentLocations { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettingsData))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// User settings in <c>%LocalAppData%\DroidDeviceStudio\settings.json</c>. Every change is saved at once;
/// a broken file is ignored (defaults) rather than blocking the start.
/// </summary>
public sealed partial class AppSettings : ObservableObject
{
    /// <summary>Languages with a translation. The first one is the fallback.</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = ["en", "de"];

    private readonly string _path;
    private readonly ILogger<AppSettings>? _logger;
    private bool _loading;

    public AppSettings(ILogger<AppSettings> logger)
        : this(Path.Combine(AppPaths.DataDirectory, "settings.json"), logger)
    {
    }

    internal AppSettings(string path, ILogger<AppSettings>? logger)
    {
        _path = path;
        _logger = logger;
        Load();
    }

    [ObservableProperty]
    public partial string? Language { get; set; }

    [ObservableProperty]
    public partial AppTheme Theme { get; set; }

    [ObservableProperty]
    public partial bool ExpertMode { get; set; }

    [ObservableProperty]
    public partial MirrorQuality MirrorQuality { get; set; }

    partial void OnMirrorQualityChanged(MirrorQuality value) => Save();

    /// <summary>"Documents\DroidDevice Studio\Backups" unless the user picked another folder.</summary>
    public static string DefaultBackupFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DroidDevice Studio", "Backups");

    [ObservableProperty]
    public partial string BackupFolder { get; set; } = DefaultBackupFolder;

    partial void OnBackupFolderChanged(string value) => Save();

    private List<BackupPart>? _backupParts;

    /// <summary>The parts ticked last time (all by default).</summary>
    public IReadOnlyList<BackupPart> BackupParts
    {
        get => _backupParts ?? [.. Enum.GetValues<BackupPart>()];
        set
        {
            _backupParts = [.. value];
            Save();
        }
    }

    /// <summary>How many virtual locations the page remembers.</summary>
    public const int MaxRecentLocations = 8;

    private List<GeoPoint> _recentLocations = [];

    /// <summary>Virtual locations used last, newest first (only on this PC).</summary>
    public IReadOnlyList<GeoPoint> RecentLocations
    {
        get => _recentLocations;
        set
        {
            _recentLocations = [.. value.Distinct().Take(MaxRecentLocations)];
            OnPropertyChanged();
            Save();
        }
    }

    private readonly Dictionary<string, WindowBounds> _mirrorWindows = new(StringComparer.Ordinal);

    /// <summary>Where the mirror window of this device was last time; null = let scrcpy decide.</summary>
    public WindowBounds? GetMirrorWindow(string serial) => _mirrorWindows.GetValueOrDefault(WindowKey(serial));

    /// <summary>Remembers (or with null forgets) the mirror window of this device.</summary>
    public void SetMirrorWindow(string serial, WindowBounds? bounds)
    {
        var key = WindowKey(serial);
        if (bounds is null ? _mirrorWindows.Remove(key) : _mirrorWindows.GetValueOrDefault(key) != bounds)
        {
            if (bounds is not null)
            {
                _mirrorWindows[key] = bounds;
            }

            Save();
        }
    }

    private static string WindowKey(string serial) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(serial)))[..16];

    /// <summary>Reads the language before the host (and its logging) exists, so the UI starts in it.</summary>
    internal static string? ReadLanguage(string path)
    {
        try
        {
            return File.Exists(path) ? Normalize(Deserialize(File.ReadAllText(path))?.Language) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void ApplyTheme()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = Theme switch
            {
                AppTheme.Light => ThemeVariant.Light,
                AppTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    partial void OnThemeChanged(AppTheme value)
    {
        ApplyTheme();
        Save();
    }

    partial void OnLanguageChanged(string? value) => Save();

    partial void OnExpertModeChanged(bool value) => Save();

    private static string? Normalize(string? language)
        => language is not null && SupportedLanguages.Contains(language) ? language : null;

    private static AppSettingsData? Deserialize(string json)
        => JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettingsData);

    private void Load()
    {
        AppSettingsData? data = null;
        try
        {
            if (File.Exists(_path))
            {
                data = Deserialize(File.ReadAllText(_path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning(ex, "Settings could not be read, using defaults");
        }

        _loading = true;
        try
        {
            Language = Normalize(data?.Language);
            Theme = data is not null && Enum.IsDefined(data.Theme) ? data.Theme : AppTheme.System;
            ExpertMode = data?.ExpertMode ?? false;
            MirrorQuality = data?.MirrorQuality is { } quality && Enum.IsDefined(quality) ? quality : MirrorQuality.Original;
            BackupFolder = data?.BackupFolder is { Length: > 0 } folder ? folder : DefaultBackupFolder;
            _backupParts = data?.BackupParts?.Where(p => Enum.IsDefined(p)).ToList();
            _recentLocations = [.. (data?.RecentLocations ?? []).Select(GeoInput.Parse).OfType<GeoPoint>().Distinct().Take(MaxRecentLocations)];
            _mirrorWindows.Clear();
            foreach (var (key, bounds) in data?.MirrorWindows ?? [])
            {
                if (bounds is { Width: > 0, Height: > 0 })
                {
                    _mirrorWindows[key] = bounds;
                }
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save()
    {
        if (_loading)
        {
            return;
        }

        var data = new AppSettingsData
        {
            Language = Language,
            Theme = Theme,
            ExpertMode = ExpertMode,
            MirrorQuality = MirrorQuality,
            MirrorWindows = _mirrorWindows.Count > 0 ? new Dictionary<string, WindowBounds>(_mirrorWindows, StringComparer.Ordinal) : null,
            BackupFolder = BackupFolder == DefaultBackupFolder ? null : BackupFolder,
            BackupParts = _backupParts,
            RecentLocations = _recentLocations.Count == 0 ? null : [.. _recentLocations.Select(p => p.ToInvariantString())],
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            // Write next to it and swap, so a crash mid-write never leaves half a file.
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, SettingsJsonContext.Default.AppSettingsData));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Settings could not be saved");
        }
    }
}
