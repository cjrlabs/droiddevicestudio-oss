using DroidDeviceStudio.Core.Files;

namespace DroidDeviceStudio.Backup;

/// <summary>A file on the device as the mirror sees it.</summary>
public sealed record DeviceFile(string Path, long Size, DateTimeOffset Modified);

/// <param name="Copy">New on the device, or changed (other size or time) since the last backup.</param>
/// <param name="Unchanged">Already in the backup as it is.</param>
public sealed record MirrorPlan(IReadOnlyList<(DeviceFile File, string LocalPath)> Copy, int Unchanged)
{
    public long CopyBytes => Copy.Sum(c => c.File.Size);
}

/// <summary>
/// Which files of the internal storage go into the mirror, and where. Pure functions: the device listing and the
/// manifest in, the plan out.
/// </summary>
public static class MirrorPlanner
{
    public const string StorageRoot = "/sdcard";

    /// <summary>
    /// Leaves out what isn't the user's: Android/ (app data, unreadable anyway, and huge game data), hidden folders and
    /// files (".thumbnails", ".trashed-…" of the trash), and half-written ".part" files.
    /// </summary>
    public static bool IsBackedUp(string devicePath) => IsBackedUp(devicePath, StorageRoot);

    /// <summary>
    /// The same rules below any storage root (an SD card: "/storage/1234-ABCD"); there also without LOST.DIR (file
    /// system repairs) and Windows' "System Volume Information" (hidden by its own rules on a card used in a PC).
    /// </summary>
    public static bool IsBackedUp(string devicePath, string root)
    {
        ArgumentNullException.ThrowIfNull(devicePath);
        ArgumentNullException.ThrowIfNull(root);
        if (!devicePath.StartsWith(root + "/", StringComparison.Ordinal))
        {
            return false;
        }

        var segments = devicePath[(root.Length + 1)..].Split('/');
        return segments[0] is not ("Android" or "LOST.DIR" or "System Volume Information")
            && segments.All(s => s.Length > 0 && !s.StartsWith('.'))
            && !devicePath.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"/storage/1234-ABCD" for an SD card file, <see cref="StorageRoot"/> for the internal storage.</summary>
    public static string RootOf(string devicePath)
    {
        ArgumentNullException.ThrowIfNull(devicePath);
        var segments = devicePath.Split('/');
        return segments.Length > 3 && segments[1] == "storage" && segments[2] is not ("emulated" or "self")
            ? "/storage/" + segments[2]
            : StorageRoot;
    }

    /// <summary>Photos and videos (by extension), the "Photos &amp; videos" choice; everything else is "Other files".</summary>
    public static bool IsMedia(string devicePath) => Core.Media.MediaParsers.IsMediaFile(System.IO.Path.GetFileName(devicePath));

    /// <summary>"/sdcard/DCIM/Camera/a.jpg" → "Internal storage\DCIM\Camera\a.jpg" (names Windows refuses are adjusted).</summary>
    public static string LocalPath(string storageFolder, string devicePath) => LocalPath(storageFolder, devicePath, StorageRoot);

    public static string LocalPath(string localFolder, string devicePath, string root)
    {
        ArgumentNullException.ThrowIfNull(devicePath);
        ArgumentNullException.ThrowIfNull(root);
        var relative = devicePath[(root.Length + 1)..].Split('/').Select(RemoteFiles.ToWindowsName);
        return System.IO.Path.Combine([localFolder, .. relative]);
    }

    public static MirrorPlan Plan(IEnumerable<DeviceFile> deviceFiles, BackupManifest manifest, bool media, bool otherFiles)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return Plan(deviceFiles, manifest, media, otherFiles, StorageRoot, manifest.StorageFolder);
    }

    /// <summary>The plan for one storage root, mirrored into <paramref name="localFolder"/> of the backup.</summary>
    public static MirrorPlan Plan(IEnumerable<DeviceFile> deviceFiles, BackupManifest manifest, bool media, bool otherFiles, string root, string localFolder)
    {
        ArgumentNullException.ThrowIfNull(deviceFiles);
        ArgumentNullException.ThrowIfNull(manifest);
        var known = manifest.Files.ToDictionary(f => f.DevicePath, StringComparer.Ordinal);
        var used = manifest.Files.Select(f => f.LocalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copy = new List<(DeviceFile, string)>();
        var unchanged = 0;
        foreach (var file in deviceFiles)
        {
            if (!IsBackedUp(file.Path, root) || (IsMedia(file.Path) ? !media : !otherFiles))
            {
                continue;
            }

            if (known.TryGetValue(file.Path, out var saved)
                && saved.Size == file.Size
                && Math.Abs(saved.ModifiedUnixMs - file.Modified.ToUnixTimeMilliseconds()) < 2000)
            {
                unchanged++;
                continue;
            }

            copy.Add((file, saved?.LocalPath ?? Unique(LocalPath(localFolder, file.Path, root), used)));
        }

        return new MirrorPlan(copy, unchanged);
    }

    /// <summary>Two device names that Windows sees as one ("a:b" and "a_b") get " (2)".</summary>
    private static string Unique(string path, HashSet<string> used)
    {
        var candidate = path;
        for (var i = 2; !used.Add(candidate); i++)
        {
            candidate = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(path) ?? "",
                $"{System.IO.Path.GetFileNameWithoutExtension(path)} ({i.ToString(System.Globalization.CultureInfo.InvariantCulture)}){System.IO.Path.GetExtension(path)}");
        }

        return candidate;
    }

    /// <summary>Records a copied file in the index (device path → entry); the caller writes the index back to the manifest.</summary>
    public static void Record(Dictionary<string, MirroredFile> index, DeviceFile file, string localPath)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(file);
        index[file.Path] = new MirroredFile(file.Path, localPath, file.Size, file.Modified.ToUnixTimeMilliseconds());
    }
}
