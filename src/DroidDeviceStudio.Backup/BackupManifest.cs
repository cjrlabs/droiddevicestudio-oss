using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace DroidDeviceStudio.Backup;

/// <summary>
/// manifest.json in a device's backup folder. Files and apps are a mirror (the newest copy of each, nothing is ever
/// deleted because it's gone from the phone); contacts and messages are kept per backup run in a dated folder
/// ("snapshot"). Paths are relative to the backup folder, so the folder can be moved or copied as a whole.
/// </summary>
public sealed class BackupManifest
{
    public const string FileName = "manifest.json";

    /// <summary>Raised when the format changes in a way older versions can't read.</summary>
    public const int CurrentFormat = 1;

    public int FormatVersion { get; set; } = CurrentFormat;

    /// <summary>Hash of the serial number (<see cref="DeviceKeys.From"/>), to find the folder again; not the number itself.</summary>
    public string DeviceKey { get; set; } = "";

    public string DeviceName { get; set; } = "";

    public string? Manufacturer { get; set; }

    public string? Model { get; set; }

    public DateTimeOffset Created { get; set; }

    public DateTimeOffset? LastBackup { get; set; }

    /// <summary>Folder names chosen when the backup was created (in the language of that time); kept afterwards.</summary>
    public string StorageFolder { get; set; } = "Internal storage";

    public string AppsFolder { get; set; } = "Apps";

    public string SnapshotsFolder { get; set; } = "Snapshots";

    /// <summary>SD cards and USB sticks (volume id such as "1234-ABCD" → folder name), each mirrored on its own.</summary>
    public Dictionary<string, string> VolumeFolders { get; set; } = [];

    public List<MirroredFile> Files { get; set; } = [];

    public List<BackupApp> Apps { get; set; } = [];

    /// <summary>Oldest first.</summary>
    public List<BackupSnapshot> Snapshots { get; set; } = [];
}

/// <param name="DevicePath">"/sdcard/DCIM/Camera/IMG_1.jpg".</param>
/// <param name="LocalPath">Relative to the backup folder, Windows separators.</param>
public sealed record MirroredFile(string DevicePath, string LocalPath, long Size, long ModifiedUnixMs);

/// <param name="LocalPath">The .apk, or .apks for an app in several parts; relative to the backup folder.</param>
public sealed record BackupApp(string PackageName, string? Label, string? VersionName, long? VersionCode, string LocalPath, long Size);

/// <summary>What one backup run saved besides the mirror.</summary>
public sealed class BackupSnapshot
{
    /// <summary>Relative to the backup folder, e.g. "Snapshots\2026-12-03 15-40".</summary>
    public string Folder { get; set; } = "";

    public DateTimeOffset Created { get; set; }

    /// <summary>Contacts, messages and calls are in <see cref="BackupFiles.Vault"/> behind a password.</summary>
    public bool Encrypted { get; set; }

    public int? Contacts { get; set; }

    public int? Sms { get; set; }

    public int? Mms { get; set; }

    public int? Calls { get; set; }

    /// <summary>Apps known at that time (the APKs themselves are in the mirror).</summary>
    public int? Apps { get; set; }

    /// <summary>Settings from <c>SettingsCatalog</c> saved in this run, and saved Wi-Fi networks (names only).</summary>
    public int? Settings { get; set; }

    public int? WifiNetworks { get; set; }

    /// <summary>Files in the mirror after this run (for the overview).</summary>
    public int? StorageFiles { get; set; }

    /// <summary>Parts left out, with the reason (<see cref="BackupPart"/> name → reason as text).</summary>
    public Dictionary<string, string> Skipped { get; set; } = [];
}

/// <summary>The parts a backup can hold.</summary>
public enum BackupPart
{
    Media,
    OtherFiles,
    Apps,
    Contacts,
    Messages,
    Calls,

    /// <summary>SD cards / USB storage, filtered like the internal storage (photos and videos, other files).</summary>
    SdCard,

    /// <summary>Tones, volumes, display and time settings, the list of saved Wi-Fi networks.</summary>
    Settings,
}

/// <summary>Fixed file names inside a snapshot folder (not translated: the app reads them back).</summary>
public static class BackupFiles
{
    public const string Contacts = "contacts.vcf";
    public const string Messages = "messages.xml";
    public const string Calls = "calls.xml";
    public const string AppList = "apps.json";
    public const string Settings = "settings.json";

    /// <summary>Contacts, messages and calls when the backup is encrypted.</summary>
    public const string Vault = "personal-data.ddsvault";
}

public static class DeviceKeys
{
    /// <summary>First 16 hex digits of SHA-256(serial): finds a device's backup without storing its serial number.</summary>
    public static string From(string serial)
    {
        ArgumentNullException.ThrowIfNull(serial);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(serial)))[..16];
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BackupManifest))]
[JsonSerializable(typeof(List<AppListEntry>))]
[JsonSerializable(typeof(Core.Settings.DeviceSettingsData))]
internal sealed partial class BackupJsonContext : JsonSerializerContext;

/// <summary>One line of apps.json in a snapshot: what was installed at that time.</summary>
public sealed record AppListEntry(string PackageName, string? Label, string? VersionName, long? VersionCode, string? Installer, bool InBackup);
