using System.Globalization;
using System.Text;

namespace DroidDeviceStudio.Core.Files;

public enum RemoteEntryKind
{
    File,
    Directory,

    /// <summary>Sockets, devices, pipes: shown, but nothing to copy.</summary>
    Other,
}

/// <summary>One entry of a device folder. <paramref name="Path"/> is absolute, without a trailing slash.</summary>
public sealed record RemoteEntry(string Name, string Path, RemoteEntryKind Kind, long Size, DateTimeOffset Modified)
{
    public bool IsDirectory => Kind == RemoteEntryKind.Directory;

    public bool IsHidden => Name.StartsWith('.');
}

/// <summary>A storage the user can browse: internal storage or an SD card / USB stick.</summary>
public sealed record StorageVolume(string Path, bool IsInternal, string Id, long? TotalBytes, long? FreeBytes);

/// <summary>Why a device file operation failed, in categories the UI can explain.</summary>
public enum RemoteFileProblem
{
    Unknown,
    NotFound,
    AccessDenied,
    AlreadyExists,
    NoSpace,
    ReadOnly,
}

/// <summary>A file operation on the device failed; <see cref="Problem"/> says why, the message holds the shell output.</summary>
public sealed class RemoteFileException : Exception
{
    public RemoteFileException()
    {
    }

    public RemoteFileException(string message)
        : base(message)
    {
    }

    public RemoteFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public RemoteFileException(RemoteFileProblem problem, string message)
        : base(message)
    {
        Problem = problem;
    }

    public RemoteFileProblem Problem { get; }
}

/// <summary>
/// Device paths, shell quoting and the parsers for listing folders. Pure functions.
/// Listing uses <c>find DIR/ -mindepth 1 -maxdepth 1 -exec stat -L -c '%f|%s|%Y|%n' {} +</c>: type, 64-bit size and
/// time in one go, hidden files included, no <c>ls</c> parsing. The name comes last, so "|" in names is fine; a name
/// with a line break is skipped (malformed line).
/// </summary>
public static class RemoteFiles
{
    /// <summary>Internal storage as apps and users know it. A symlink on the device; the trailing "/" in the commands follows it.</summary>
    public const string InternalRoot = "/sdcard";

    /// <summary>The whole file system, shown read-only in expert mode.</summary>
    public const string SystemRoot = "/";

    /// <summary>Absolute and without "." or ".." segments: the only paths the file service accepts at all.</summary>
    public static bool IsClean(string path)
        => !string.IsNullOrEmpty(path) && path[0] == '/' && !path.Split('/').Any(s => s is "." or "..");

    /// <summary>
    /// Inside the shared storage (internal /sdcard or an SD card/USB stick under /storage/&lt;id&gt;): the only place
    /// the app writes to. <paramref name="allowRoot"/>: the volume root itself counts (listing, uploading into it,
    /// but not deleting or renaming it).
    /// </summary>
    public static bool IsSharedStorage(string path, bool allowRoot)
    {
        if (!IsClean(path))
        {
            return false;
        }

        var normalized = path.TrimEnd('/');
        var segments = normalized.Split('/');
        var isRoot = normalized == InternalRoot
                     || (segments.Length == 3 && segments[1] == "storage" && segments[2] is not ("" or "emulated" or "self"));
        var inside = IsInside(normalized, InternalRoot)
                     || (segments.Length >= 3 && segments[1] == "storage" && segments[2] is not ("" or "emulated" or "self"));
        return inside && (allowRoot || !isRoot);
    }

    /// <summary>Kernel views (/proc, /sys, /dev): endless or looping trees, so folders there are never copied as a whole.</summary>
    public static bool IsPseudoFileSystem(string path)
        => IsInside(path, "/proc") || IsInside(path, "/sys") || IsInside(path, "/dev");

    private const string StatFormat = "'%f|%s|%Y|%n'";
    private const string ExitMarker = "dds-exit:";

    /// <summary>Single-quotes <paramref name="value"/> for the device shell: nothing inside is expanded.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", @"'\''", StringComparison.Ordinal) + "'";
    }

    public static string Combine(string folder, string name)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return folder.EndsWith('/') ? folder + name : folder + "/" + name;
    }

    /// <summary>The parent folder; "/" stays "/".</summary>
    public static string Parent(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash <= 0 ? "/" : trimmed[..slash];
    }

    public static string NameOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="root"/> itself or lies inside it.</summary>
    public static bool IsInside(string path, string root)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);
        var r = root.TrimEnd('/');
        return path == r || path.StartsWith(r + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Null when <paramref name="name"/> works as a file or folder name in shared storage; else why not. "/" and NUL
    /// never work, "." / ".." mean something else, and Android's storage layer refuses the FAT characters
    /// <c>"*:&lt;&gt;?\|</c> ("Operation not permitted", seen on a Z Flip4). 255 bytes is the file system limit.
    /// </summary>
    public static NameProblem? CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return NameProblem.Empty;
        }

        if (name is "." or ".." || name.Any(c => c < 32 || "/\"*:<>?\\|".Contains(c, StringComparison.Ordinal)))
        {
            return NameProblem.InvalidCharacters;
        }

        return Encoding.UTF8.GetByteCount(name) > 255 ? NameProblem.TooLong : null;
    }

    /// <summary>One level of <paramref name="folder"/>.</summary>
    public static string ListCommand(string folder) => FindCommand(folder, "-mindepth 1 -maxdepth 1");

    /// <summary>Everything below <paramref name="folder"/>, for copying whole folders.</summary>
    public static string ListTreeCommand(string folder) => FindCommand(folder, "-mindepth 1");

    /// <summary>
    /// Files below <paramref name="folder"/> without Android/ (app data) and without hidden files and folders, which
    /// find doesn't even enter: the listing for a backup.
    /// </summary>
    public static string ListBackupTreeCommand(string folder)
    {
        var root = folder.TrimEnd('/');
        return $"find {Quote(root + "/")} -mindepth 1 \\( -path {Quote(root + "/Android")} -o -name '.*' \\) -prune -o -type f -exec stat -L -c {StatFormat} {{}} + 2>&1; echo {ExitMarker}$?";
    }

    // The exit marker separates "empty folder" from "folder unreadable": find prints errors but may still list some.
    private static string FindCommand(string folder, string depth)
        => $"find {Quote(folder.TrimEnd('/') + "/")} {depth} -exec stat -L -c {StatFormat} {{}} + 2>&1; echo {ExitMarker}$?";

    /// <summary>
    /// Entries of a listing. Throws when find failed and listed nothing (folder missing or unreadable). Single
    /// unreadable entries inside a readable folder (find returns 1 then too) are skipped.
    /// </summary>
    /// <exception cref="RemoteFileException">The folder itself could not be read.</exception>
    public static IReadOnlyList<RemoteEntry> ParseListing(string output, string folder)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(folder);
        var entries = new List<RemoteEntry>();
        var errors = new List<string>();
        int? exit = null;
        var prefix = folder.TrimEnd('/') + "/";
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith(ExitMarker, StringComparison.Ordinal))
            {
                exit = int.TryParse(line.AsSpan(ExitMarker.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ? code : -1;
            }
            else if (ParseLine(line, prefix) is { } entry)
            {
                entries.Add(entry);
            }
            else if (line.Length > 0)
            {
                errors.Add(line);
            }
        }

        if (exit is null || (exit != 0 && entries.Count == 0 && errors.Count > 0))
        {
            var message = errors.Count > 0 ? string.Join('\n', errors) : output.Trim();
            throw new RemoteFileException(Classify(message), message);
        }

        return entries;
    }

    /// <summary>The usual shell error texts (toybox, mksh) in categories.</summary>
    public static RemoteFileProblem Classify(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output switch
        {
            _ when output.Contains("No such file", StringComparison.OrdinalIgnoreCase) => RemoteFileProblem.NotFound,
            _ when output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
                   || output.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase) => RemoteFileProblem.AccessDenied,
            _ when output.Contains("File exists", StringComparison.OrdinalIgnoreCase) => RemoteFileProblem.AlreadyExists,
            _ when output.Contains("No space left", StringComparison.OrdinalIgnoreCase) => RemoteFileProblem.NoSpace,
            _ when output.Contains("Read-only file system", StringComparison.OrdinalIgnoreCase) => RemoteFileProblem.ReadOnly,
            _ => RemoteFileProblem.Unknown,
        };
    }

    /// <summary>
    /// The storages under /storage besides the internal one: <c>ls /storage</c> lists "emulated", "self" and one
    /// folder per SD card or USB stick (named by its volume id, e.g. "1A2B-3C4D").
    /// </summary>
    public static IReadOnlyList<string> ParseExternalVolumes(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return [.. output.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l is not ("emulated" or "self") && !l.Contains(' ', StringComparison.Ordinal) && !l.Contains(':', StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary><c>stat -f -c '%b %f %S'</c> (blocks, free blocks, block size) → total and free bytes.</summary>
    public static (long Total, long Free)? ParseSpace(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var parts = output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var blocks)
               && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var free)
               && long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
            ? (blocks * size, free * size)
            : null;
    }

    /// <summary>
    /// "Name", "Name (2)", "Name (3)" …: the first that isn't taken, keeping the extension (like Explorer).
    /// Folders have no extension.
    /// </summary>
    public static string UniqueName(string name, bool isDirectory, Func<string, bool> taken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(taken);
        if (!taken(name))
        {
            return name;
        }

        var dot = isDirectory ? -1 : name.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} ({i.ToString(CultureInfo.InvariantCulture)}){extension}";
            if (!taken(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// A device name as a Windows file name: characters Windows forbids become "_", trailing dots and spaces go,
    /// reserved names (CON, NUL …) get a "_" in front.
    /// </summary>
    public static string ToWindowsName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(c < 32 || "<>:\"/\\|?*".Contains(c, StringComparison.Ordinal) ? '_' : c);
        }

        var result = builder.ToString().TrimEnd('.', ' ');
        if (result.Length == 0)
        {
            return "_";
        }

        var stem = result.Split('.')[0];
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        return reserved.Contains(stem, StringComparer.OrdinalIgnoreCase) ? "_" + result : result;
    }

    private static RemoteEntry? ParseLine(string line, string prefix)
    {
        // mode(hex)|size|mtime|path
        var first = line.IndexOf('|', StringComparison.Ordinal);
        var second = first < 0 ? -1 : line.IndexOf('|', first + 1);
        var third = second < 0 ? -1 : line.IndexOf('|', second + 1);
        if (third < 0
            || !int.TryParse(line.AsSpan(0, first), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var mode)
            || !long.TryParse(line.AsSpan(first + 1, second - first - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
            || !long.TryParse(line.AsSpan(second + 1, third - second - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            return null;
        }

        var path = line[(third + 1)..];
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || path.Length == prefix.Length)
        {
            return null;
        }

        // find may print "dir//name" for a folder given with a slash; normalise to single slashes.
        var relative = path[prefix.Length..].TrimStart('/');
        var kind = (mode & 0xF000) switch
        {
            0x4000 => RemoteEntryKind.Directory,
            0x8000 => RemoteEntryKind.File,
            _ => RemoteEntryKind.Other,
        };
        var full = prefix + relative;
        return new RemoteEntry(NameOf(full), full, kind, kind == RemoteEntryKind.File ? size : 0,
            DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, 253402300799)));
    }
}

public enum NameProblem
{
    Empty,
    InvalidCharacters,
    TooLong,
}
