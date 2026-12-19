using DroidDeviceStudio.Core.Shell;
using System.Globalization;

namespace DroidDeviceStudio.Core.Media;

public enum MediaKind
{
    Image,
    Video,
}

/// <summary>
/// A photo or video as MediaStore knows it. <paramref name="Path"/> uses /sdcard for internal storage, so the file
/// service accepts it. <paramref name="Date"/> is when it was taken, else when the file last changed.
/// </summary>
public sealed record MediaItem(
    long Id,
    MediaKind Kind,
    string Path,
    string Name,
    string Album,
    long Size,
    DateTimeOffset Date,
    int Width,
    int Height,
    TimeSpan? Duration);

/// <summary>
/// Parsers for <c>adb shell content query --uri content://media/external/…/media</c>. Rows look like
/// <c>Row: 0 _id=1, _data=/storage/…, _display_name=a, b.jpg, …</c>: values are not quoted and may contain ", ",
/// so a value runs until ", " followed by the next expected column name. Pure functions.
/// </summary>
public static class MediaParsers
{
    // Only columns that exist since Android 7 (minSdk of the app): an unknown column fails the whole query.
    private static readonly string[] ImageColumns = ["_id", "_data", "_display_name", "bucket_display_name", "_size", "datetaken", "date_modified", "width", "height", "date_added"];
    private static readonly string[] VideoColumns = [.. ImageColumns, "duration"];

    /// <summary>
    /// Moves items into the system trash (or back): MediaStore's <c>is_trashed</c>, Android 11+. The file becomes
    /// ".trashed-&lt;expiry&gt;-name" and is erased after 30 days; the phone's gallery shows it in its trash. One
    /// update per item, by its numeric id in the URI (never a where clause that could match more). Prints
    /// "fail &lt;id&gt;" for each item the provider refused.
    /// </summary>
    public static string TrashCommand(IEnumerable<MediaItem> items, bool trashed)
    {
        ArgumentNullException.ThrowIfNull(items);
        var value = trashed ? 1 : 0;
        return string.Join("; ", items.Where(i => i.Id > 0).Select(i =>
            $"content update --uri content://media/external/{(i.Kind == MediaKind.Video ? "video" : "images")}/media/{i.Id.ToString(CultureInfo.InvariantCulture)} --bind is_trashed:i:{value} 2>&1 | grep -q -E 'Error|Exception|not found' && echo 'fail {i.Id.ToString(CultureInfo.InvariantCulture)}'"))
            + "; true";
    }

    /// <summary>Ids from the "fail &lt;id&gt;" lines of <see cref="TrashCommand"/>.</summary>
    public static IReadOnlySet<long> ParseTrashFailures(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var failed = new HashSet<long>();
        foreach (var line in output.Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith("fail ", StringComparison.Ordinal) && long.TryParse(text[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                failed.Add(id);
            }
        }

        return failed;
    }

    public static string QueryCommand(MediaKind kind)
    {
        var (uri, projection) = Query(kind);
        return $"content query --uri {uri} --projection {projection}";
    }

    /// <summary>URI and projection ("a:b:c") of the list, also for the companion's query (systems without <c>content</c>).</summary>
    public static (string Uri, string Projection) Query(MediaKind kind) => kind == MediaKind.Image
        ? ("content://media/external/images/media", string.Join(':', ImageColumns))
        : ("content://media/external/video/media", string.Join(':', VideoColumns));

    public static IReadOnlyList<MediaItem> Parse(string output, MediaKind kind)
    {
        ArgumentNullException.ThrowIfNull(output);
        var columns = kind == MediaKind.Image ? ImageColumns : VideoColumns;
        var items = new List<MediaItem>();
        foreach (var row in ContentRows.Read(output, columns))
        {
            if (ToItem(row, kind) is { } item)
            {
                items.Add(item);
            }
        }

        return items;
    }

    /// <summary>
    /// Shared storage paths as the file service wants them: "/storage/emulated/0/…" becomes "/sdcard/…" (the
    /// primary user only; other users' media is not ours to touch).
    /// </summary>
    public static string? NormalizePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        const string primary = "/storage/emulated/0/";
        if (path.StartsWith(primary, StringComparison.Ordinal))
        {
            return "/sdcard/" + path[primary.Length..];
        }

        if (path.StartsWith("/sdcard/", StringComparison.Ordinal))
        {
            return path;
        }

        // SD card / USB: /storage/1A2B-3C4D/…
        var parts = path.Split('/');
        return parts.Length > 3 && parts[1] == "storage" && parts[2] is not ("emulated" or "self" or "") ? path : null;
    }

    /// <summary>The file types the photo page accepts for copying to the device.</summary>
    public static bool IsMediaFile(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var extension = System.IO.Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
        return extension is "JPG" or "JPEG" or "PNG" or "GIF" or "WEBP" or "HEIC" or "HEIF" or "AVIF" or "BMP" or "DNG"
            or "MP4" or "MOV" or "M4V" or "3GP" or "MKV" or "WEBM" or "AVI";
    }

    private static MediaItem? ToItem(IReadOnlyDictionary<string, string> row, MediaKind kind)
    {
        if (!long.TryParse(row["_id"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            || NormalizePath(row["_data"]) is not { } path)
        {
            return null;
        }

        var name = Text(row["_display_name"]) ?? path[(path.LastIndexOf('/') + 1)..];
        var album = Text(row["bucket_display_name"]) ?? "";
        var taken = Long(row["datetaken"]) is > 0 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(ms, 253402300799999)) : (DateTimeOffset?)null;
        // A freshly pushed file can have no date_modified until MediaStore scans it again: then use when it was added.
        var seconds = Long(row["date_modified"]) is > 0 and var m ? m : Long(row["date_added"]) ?? 0;
        var modified = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, 253402300799));
        var duration = row.TryGetValue("duration", out var d) && Long(d) is > 0 and var durationMs ? TimeSpan.FromMilliseconds(durationMs) : (TimeSpan?)null;
        return new MediaItem(id, kind, path, name, album, Long(row["_size"]) ?? 0, taken ?? modified,
            (int)(Long(row["width"]) ?? 0), (int)(Long(row["height"]) ?? 0), duration);
    }

    private static string? Text(string value) => value is "NULL" or "" ? null : value;

    private static long? Long(string value)
        => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
