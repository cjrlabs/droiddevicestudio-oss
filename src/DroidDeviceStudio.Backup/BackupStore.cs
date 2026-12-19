using System.Globalization;
using System.Text.Json;

namespace DroidDeviceStudio.Backup;

/// <summary>A device's backup folder as found on disk.</summary>
public sealed record BackupFolder(string Path, BackupManifest Manifest);

/// <summary>
/// The backup root (one folder per device) on disk: finding a device's folder, reading and writing the manifest.
/// The manifest is replaced atomically, so a crash or a pulled cable never leaves half a manifest.
/// </summary>
public static class BackupStore
{
    /// <summary>All device backups directly under <paramref name="root"/>; folders without a readable manifest are skipped.</summary>
    public static IReadOnlyList<BackupFolder> List(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!Directory.Exists(root))
        {
            return [];
        }

        var found = new List<BackupFolder>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (TryLoad(folder) is { } manifest)
            {
                found.Add(new BackupFolder(folder, manifest));
            }
        }

        return [.. found.OrderByDescending(f => f.Manifest.LastBackup ?? f.Manifest.Created)];
    }

    /// <summary>The device's folder (found by its key, even after a rename), or a new one named after the device.</summary>
    public static BackupFolder OpenOrCreate(string root, string deviceKey, string deviceName, Func<BackupManifest> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        if (List(root).FirstOrDefault(f => f.Manifest.DeviceKey == deviceKey) is { } existing)
        {
            return existing;
        }

        var baseName = SafeName(deviceName);
        var name = baseName;
        for (var i = 2; Directory.Exists(System.IO.Path.Combine(root, name)); i++)
        {
            name = $"{baseName} ({i.ToString(CultureInfo.InvariantCulture)})";
        }

        var path = System.IO.Path.Combine(root, name);
        Directory.CreateDirectory(path);
        var manifest = create();
        manifest.DeviceKey = deviceKey;
        Save(path, manifest);
        return new BackupFolder(path, manifest);
    }

    public static BackupManifest? TryLoad(string folder)
    {
        var file = System.IO.Path.Combine(folder, BackupManifest.FileName);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize(stream, BackupJsonContext.Default.BackupManifest) is { DeviceKey.Length: > 0 } manifest ? manifest : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Save(string folder, BackupManifest manifest)
    {
        var file = System.IO.Path.Combine(folder, BackupManifest.FileName);
        var temp = file + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, manifest, BackupJsonContext.Default.BackupManifest);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, file, overwrite: true);
    }

    public static byte[] AppListJson(IReadOnlyList<AppListEntry> apps)
        => JsonSerializer.SerializeToUtf8Bytes([.. apps], BackupJsonContext.Default.ListAppListEntry);

    public static IReadOnlyList<AppListEntry> ReadAppList(byte[] json)
        => JsonSerializer.Deserialize(json, BackupJsonContext.Default.ListAppListEntry) ?? [];

    public static byte[] SettingsJson(Core.Settings.DeviceSettingsData data)
        => JsonSerializer.SerializeToUtf8Bytes(data, BackupJsonContext.Default.DeviceSettingsData);

    public static Core.Settings.DeviceSettingsData ReadSettings(byte[] json)
        => JsonSerializer.Deserialize(json, BackupJsonContext.Default.DeviceSettingsData) ?? new();

    /// <summary>"2026-12-03 15-40" (seconds added when two runs share a minute).</summary>
    public static string SnapshotName(DateTimeOffset time, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        var local = time.ToLocalTime();
        var name = local.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture);
        return exists(name) ? local.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) : name;
    }

    /// <summary>A device name as a folder name: characters Windows doesn't allow become "_".</summary>
    public static string SafeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]).Trim().TrimEnd('.');
        return safe.Length > 0 ? safe : "Android";
    }
}
