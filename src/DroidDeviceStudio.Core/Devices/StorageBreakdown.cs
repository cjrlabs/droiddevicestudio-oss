using System.Globalization;
using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>What fills the internal storage, in the order the page lists it.</summary>
public enum StorageCategory
{
    Apps,
    PhotosVideos,
    Audio,
    Downloads,
    Documents,

    /// <summary><c>Android/media</c>: photos and voice messages that apps like WhatsApp keep.</summary>
    AppMedia,

    OtherFiles,

    /// <summary>What's left: Android itself on the data partition, temporary files, other users.</summary>
    SystemAndOther,
}

/// <summary>A top-level folder of the internal storage (or <c>Android/media</c>).</summary>
public sealed record StorageFolder(string Name, long Bytes)
{
    public StorageCategory Category => StorageBreakdownParsers.CategoryOf(Name);
}

public sealed record StorageApp(string PackageName, AppSize Size)
{
    /// <summary>App, data and cache (data already contains the cache).</summary>
    public long Bytes => Size.AppBytes + Size.DataBytes;
}

/// <param name="Fresh">True when Android re-measured the apps just now; else its numbers can be up to a day old.</param>
public sealed record StorageBreakdown(
    StorageInfo Storage, IReadOnlyDictionary<StorageCategory, long> Categories, long CacheBytes,
    IReadOnlyList<StorageFolder> Folders, IReadOnlyList<StorageApp> Apps, bool Fresh);

public static class StorageBreakdownParsers
{
    /// <summary>
    /// Android's own storage job (<c>DiskStatsLoggingService</c>, job id 0x4449534B = "DISK"). It normally runs once a day
    /// while charging; forcing it makes the per-app sizes in <c>dumpsys diskstats</c> current. It only measures.
    /// </summary>
    public const string RefreshCommand = "cmd jobscheduler run -f android 1145656139";

    public const string RefreshStateCommand = "cmd jobscheduler get-job-state android 1145656139";

    /// <summary>
    /// Every top-level folder of the internal storage except <c>Android</c> (app data, counted under the apps), plus
    /// <c>Android/media</c>; and the loose files at the top. "D|kilobytes|name" and "F|bytes".
    /// </summary>
    public const string FoldersCommand =
        "cd /sdcard && for d in * .[!.]* Android/media; do if [ -d \"$d\" ] && [ \"$d\" != Android ]; then echo \"D|$(du -sk \"$d\" 2>/dev/null | cut -f1)|$d\"; "
        + "elif [ -f \"$d\" ]; then echo \"F|$(stat -c %s \"$d\" 2>/dev/null)\"; fi; done";

    public const string AppMediaFolder = "Android/media";

    /// <summary>The job has run when its state is no longer "active" or "ready" (pending).</summary>
    public static bool IsRefreshRunning(string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Contains("active", StringComparison.Ordinal) || state.Contains("ready", StringComparison.Ordinal);
    }

    /// <summary>"Running job [FORCED]"; older or locked-down systems answer with an error.</summary>
    public static bool RefreshStarted(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Contains("Running job", StringComparison.Ordinal);
    }

    /// <returns>The folders (largest first) and the size of the loose files.</returns>
    public static (IReadOnlyList<StorageFolder> Folders, long LooseFileBytes) ParseFolders(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var folders = new List<StorageFolder>();
        long loose = 0;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var parts = line.Split('|', 3);
            if (parts is ["D", var kb, var name] && name.Length > 0
                && long.TryParse(kb, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k))
            {
                folders.Add(new StorageFolder(name, k * 1024));
            }
            else if (parts is ["F", var bytes] && long.TryParse(bytes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
            {
                loose += b;
            }
        }

        return ([.. folders.OrderByDescending(f => f.Bytes).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)], loose);
    }

    public static StorageCategory CategoryOf(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (string.Equals(folder, AppMediaFolder, StringComparison.OrdinalIgnoreCase))
        {
            return StorageCategory.AppMedia;
        }

        return folder.ToUpperInvariant() switch
        {
            "DCIM" or "PICTURES" or "MOVIES" or "SCREENSHOTS" => StorageCategory.PhotosVideos,
            "MUSIC" or "PODCASTS" or "RINGTONES" or "ALARMS" or "NOTIFICATIONS" or "AUDIOBOOKS" or "RECORDINGS" => StorageCategory.Audio,
            "DOWNLOAD" or "DOWNLOADS" => StorageCategory.Downloads,
            "DOCUMENTS" => StorageCategory.Documents,
            _ => StorageCategory.OtherFiles,
        };
    }

    /// <summary>
    /// Puts the numbers together. Apps come from Android's statistics (their data includes <c>Android/data</c> and
    /// <c>Android/obb</c>, which is why the folder list leaves those out); the rest of the used space is "system and other".
    /// </summary>
    public static StorageBreakdown Combine(
        StorageInfo storage, IReadOnlyDictionary<string, AppSize> appSizes, IReadOnlyList<StorageFolder> folders, long looseFileBytes, bool fresh)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(appSizes);
        ArgumentNullException.ThrowIfNull(folders);
        var apps = appSizes.Select(a => new StorageApp(a.Key, a.Value)).Where(a => a.Bytes > 0).OrderByDescending(a => a.Bytes).ToList();
        var categories = Enum.GetValues<StorageCategory>().ToDictionary(c => c, _ => 0L);
        categories[StorageCategory.Apps] = apps.Sum(a => a.Bytes);
        foreach (var folder in folders)
        {
            categories[folder.Category] += folder.Bytes;
        }

        categories[StorageCategory.OtherFiles] += looseFileBytes;
        var counted = categories.Values.Sum();
        categories[StorageCategory.SystemAndOther] = Math.Max(0, storage.UsedBytes - counted);
        return new StorageBreakdown(storage, categories, apps.Sum(a => a.Size.CacheBytes), folders, apps, fresh);
    }
}
