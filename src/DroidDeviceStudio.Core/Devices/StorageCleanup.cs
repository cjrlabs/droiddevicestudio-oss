using System.Globalization;
using DroidDeviceStudio.Core.Files;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>A file the cleanup suggests (large file or installation file).</summary>
public sealed record CleanupFile(string Path, long Bytes, DateTimeOffset Modified)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>"Download", "DCIM/Camera" – relative to the internal storage.</summary>
    public string Folder
    {
        get
        {
            var parent = RemoteFiles.Parent(Path);
            return parent.StartsWith(StorageCleanupParsers.Root + "/", StringComparison.Ordinal) ? parent[(StorageCleanupParsers.Root.Length + 1)..] : parent;
        }
    }

    public bool IsApk => Path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A thumbnail folder (<c>.thumbnails</c>): Android recreates the previews when needed.</summary>
public sealed record ThumbnailFolder(string Path, long Bytes);

/// <summary>What could go: installation files, large files and thumbnails. App caches come from the storage breakdown.</summary>
public sealed record CleanupScan(IReadOnlyList<CleanupFile> Apks, IReadOnlyList<CleanupFile> LargeFiles, IReadOnlyList<ThumbnailFolder> Thumbnails)
{
    public long ThumbnailBytes => Thumbnails.Sum(t => t.Bytes);
}

public static class StorageCleanupParsers
{
    public const string Root = RemoteFiles.InternalRoot;

    /// <summary>Files from this size on count as large.</summary>
    public const long LargeFileBytes = 50L * 1000 * 1000;

    /// <summary>The lists stay short: the largest ones are what makes a difference.</summary>
    public const int MaxFiles = 30;

    private const string Marker = "@@dds:";

    private static readonly string[] ThumbnailFolders = ["DCIM/.thumbnails", "Pictures/.thumbnails", "Movies/.thumbnails", "Music/.thumbnails"];

    /// <summary>
    /// Large files and installation files in the internal storage (without <c>Android</c> and hidden folders), then the
    /// sizes of the thumbnail folders. "size|mtime|path" and "kilobytes|path".
    /// </summary>
    public static readonly string ScanCommand =
        $"echo '{Marker}files'; find {Root}/ \\( -path {Root}/Android -o -name '.*' \\) -prune -o -type f \\( -size +{LargeFileBytes / 1024}k -o -iname '*.apk' \\) "
        + "-exec stat -L -c '%s|%Y|%n' {} + 2>/dev/null; "
        + $"echo '{Marker}thumbnails'; for d in {string.Join(' ', ThumbnailFolders.Select(f => $"{Root}/{f}"))}; do [ -d \"$d\" ] && echo \"$(du -sk \"$d\" 2>/dev/null | cut -f1)|$d\"; done";

    /// <summary>
    /// Asks Android to free this much space by clearing app caches: a huge number clears them all. Needs no app to be
    /// closed and touches no personal data; apps load the content again when needed.
    /// </summary>
    public const string TrimCachesCommand = "pm trim-caches 1000G";

    /// <summary><c>pm</c> prints nothing on success, an "Error"/"Exception" line otherwise.</summary>
    public static bool TrimSucceeded(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return !output.Contains("Error", StringComparison.OrdinalIgnoreCase) && !output.Contains("Exception", StringComparison.Ordinal);
    }

    public static CleanupScan ParseScan(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var files = new List<CleanupFile>();
        var thumbnails = new List<ThumbnailFolder>();
        string? part = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith(Marker, StringComparison.Ordinal))
            {
                part = line[Marker.Length..];
                continue;
            }

            if (part == "files")
            {
                var fields = line.Split('|', 3);
                if (fields.Length == 3
                    && long.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
                    && long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mtime)
                    && fields[2].StartsWith(Root + "/", StringComparison.Ordinal))
                {
                    files.Add(new CleanupFile(fields[2].Replace("//", "/", StringComparison.Ordinal), size, DateTimeOffset.FromUnixTimeSeconds(mtime)));
                }
            }
            else if (part == "thumbnails")
            {
                var fields = line.Split('|', 2);
                if (fields.Length == 2 && long.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) && kb > 0)
                {
                    thumbnails.Add(new ThumbnailFolder(fields[1], kb * 1024));
                }
            }
        }

        // An APK of 80 MB is listed once, as an installation file.
        var apks = files.Where(f => f.IsApk).OrderByDescending(f => f.Bytes).Take(MaxFiles).ToList();
        var large = files.Where(f => !f.IsApk && f.Bytes >= LargeFileBytes).OrderByDescending(f => f.Bytes).Take(MaxFiles).ToList();
        return new CleanupScan(apks, large, thumbnails);
    }
}
