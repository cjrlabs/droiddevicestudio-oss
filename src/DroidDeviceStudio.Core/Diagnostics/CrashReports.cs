using System.Globalization;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Diagnostics;

public enum CrashKind
{
    /// <summary>An app stopped with an exception ("App keeps stopping").</summary>
    AppCrash,

    /// <summary>An app didn't respond ("App isn't responding").</summary>
    AppNotResponding,

    /// <summary>Native code crashed (tombstone, signal).</summary>
    NativeCrash,

    /// <summary>The Android system itself crashed or restarted.</summary>
    SystemCrash,

    /// <summary>Kernel log saved after a restart, boot and audit records: background, not problems.</summary>
    SystemLog,
}

/// <summary>One entry of the device's DropBox (as listed by <c>dumpsys dropbox</c>).</summary>
/// <param name="Index">Position among entries with the same timestamp (needed to open the right one).</param>
public sealed record CrashReport(DateTime Time, string Tag, CrashKind Kind, long Size, string Preview, int Index)
{
    /// <summary>The app or process named in the preview, e.g. "com.example.app"; null if none.</summary>
    public string? Process { get; init; }
}

/// <summary>What the report says, in a form the UI can explain.</summary>
public sealed record CrashSummary(
    CrashKind Kind,
    string? Process,
    string? AppVersion,
    string? Exception,
    string? Message,
    string? Signal,
    CrashHint Hint);

/// <summary>Plain-language hints; texts live in the app resources.</summary>
public enum CrashHint
{
    None,
    OutOfMemory,
    NullReference,
    MainThreadBlocked,
    NativeMemoryError,
    Abort,
    Permission,
    SystemRestart,
}

public static partial class DropBox
{
    /// <summary>Tags that are problems; everything else in the DropBox is noise for users.</summary>
    private static readonly Dictionary<string, CrashKind> Kinds = new(StringComparer.Ordinal)
    {
        ["data_app_crash"] = CrashKind.AppCrash,
        ["system_app_crash"] = CrashKind.AppCrash,
        ["data_app_anr"] = CrashKind.AppNotResponding,
        ["system_app_anr"] = CrashKind.AppNotResponding,
        ["data_app_native_crash"] = CrashKind.NativeCrash,
        ["system_app_native_crash"] = CrashKind.NativeCrash,
        ["SYSTEM_TOMBSTONE"] = CrashKind.NativeCrash,
        ["system_server_crash"] = CrashKind.SystemCrash,
        ["system_server_anr"] = CrashKind.SystemCrash,
        ["system_server_watchdog"] = CrashKind.SystemCrash,
        ["system_server_native_crash"] = CrashKind.SystemCrash,
        ["SYSTEM_RESTART"] = CrashKind.SystemCrash,
        ["SYSTEM_FSCK"] = CrashKind.SystemLog,
        ["SYSTEM_BOOT"] = CrashKind.SystemLog,
        ["SYSTEM_AUDIT"] = CrashKind.SystemLog,
        ["SYSTEM_RECOVERY_LOG"] = CrashKind.SystemLog,
    };

    /// <summary>Kind of a tag, or null for tags the app doesn't show (clock, storage_trim, wtf …).</summary>
    public static CrashKind? KindOf(string tag)
    {
        if (Kinds.TryGetValue(tag, out var kind))
        {
            return kind;
        }

        // SYSTEM_TOMBSTONE_PROTO_WITH_HEADERS, SYSTEM_LAST_KMSG_0_20261123_110530_NP …
        return tag.StartsWith("SYSTEM_TOMBSTONE", StringComparison.Ordinal) ? CrashKind.NativeCrash
            : tag.StartsWith("SYSTEM_LAST_KMSG", StringComparison.Ordinal) ? CrashKind.SystemLog
            : null;
    }

    /// <summary>Parses the listing: header lines "2026-11-23 11:04:39 tag (text, 34 bytes)" and indented previews.</summary>
    public static IReadOnlyList<CrashReport> ParseList(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var reports = new List<CrashReport>();
        var perSecond = new Dictionary<DateTime, int>();
        CrashReport? current = null;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var header = Header().Match(line);
            if (header.Success)
            {
                Flush();
                var time = DateTime.ParseExact(header.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                var index = perSecond.TryGetValue(time, out var n) ? n : 0;
                perSecond[time] = index + 1;

                var tag = header.Groups["tag"].Value;
                current = KindOf(tag) is { } kind
                    ? new CrashReport(time, tag, kind, long.TryParse(header.Groups["size"].Value, CultureInfo.InvariantCulture, out var size) ? size : 0, "", index)
                    : null;
                continue;
            }

            if (current is not null && line.StartsWith("    ", StringComparison.Ordinal))
            {
                current = current with { Preview = current.Preview.Length == 0 ? line.Trim() : current.Preview + "\n" + line.Trim() };
            }
        }

        Flush();
        reports.Reverse(); // newest first
        return reports;

        void Flush()
        {
            if (current is not null)
            {
                reports.Add(current with { Process = ProcessOf(current.Preview) });
            }

            current = null;
        }
    }

    /// <summary>
    /// Picks one entry from <c>dumpsys dropbox --print '&lt;time&gt;'</c>: entries are separated by a line of
    /// '=' and start with the same header as in the listing.
    /// </summary>
    public static string? ExtractEntry(string printOutput, CrashReport report)
    {
        ArgumentNullException.ThrowIfNull(printOutput);
        ArgumentNullException.ThrowIfNull(report);
        var blocks = Separator().Split(printOutput);
        var index = 0;
        foreach (var block in blocks)
        {
            var text = block.Trim('\r', '\n');
            var newline = text.IndexOf('\n', StringComparison.Ordinal);
            var first = (newline < 0 ? text : text[..newline]).TrimEnd('\r');
            var header = Header().Match(first);
            if (!header.Success)
            {
                continue;
            }

            if (DateTime.ParseExact(header.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) != report.Time)
            {
                continue;
            }

            if (index++ == report.Index && header.Groups["tag"].Value == report.Tag)
            {
                return newline < 0 ? "" : text[(newline + 1)..];
            }
        }

        return null;
    }

    /// <summary>Reads the important lines of an app crash, ANR or tombstone.</summary>
    public static CrashSummary Summarize(CrashKind kind, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var process = ProcessOf(content);
        var package = Field(content, "Package");
        var version = package is not null && VersionInPackage().Match(package) is { Success: true } v ? v.Groups[1].Value : null;

        string? exception = null;
        string? message = null;
        var exceptionLine = ExceptionLine().Match(content);
        if (exceptionLine.Success)
        {
            exception = exceptionLine.Groups["type"].Value;
            message = exceptionLine.Groups["message"].Success ? exceptionLine.Groups["message"].Value.Trim() : null;
        }

        var signal = Signal().Match(content) is { Success: true } s ? s.Groups[1].Value : null;
        var subject = Field(content, "Subject");

        var hint = kind switch
        {
            CrashKind.AppNotResponding => CrashHint.MainThreadBlocked,
            CrashKind.SystemCrash => CrashHint.SystemRestart,
            _ when exception?.EndsWith("OutOfMemoryError", StringComparison.Ordinal) == true => CrashHint.OutOfMemory,
            _ when exception?.EndsWith("NullPointerException", StringComparison.Ordinal) == true => CrashHint.NullReference,
            _ when exception?.EndsWith("SecurityException", StringComparison.Ordinal) == true => CrashHint.Permission,
            _ when signal is "SIGSEGV" or "SIGBUS" => CrashHint.NativeMemoryError,
            _ when signal is "SIGABRT" => CrashHint.Abort,
            _ => CrashHint.None,
        };

        return new CrashSummary(kind, process, version, exception, message ?? subject, signal, hint);
    }

    private static string? ProcessOf(string preview)
        => Field(preview, "Process") ?? (Tombstone().Match(preview) is { Success: true } t ? t.Groups[1].Value : null);

    private static string? Field(string text, string name)
    {
        var match = Regex.Match(text, "^" + Regex.Escape(name) + @":\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}) (?<tag>\S+) \((?<type>[^,)]*)(?:, (?<size>\d+) bytes)?\)")]
    private static partial Regex Header();

    [GeneratedRegex(@"\r?\n=+\r?\n")]
    private static partial Regex Separator();

    [GeneratedRegex(@">>> (\S+) <<<")]
    private static partial Regex Tombstone();

    [GeneratedRegex(@"\sv\d+ \(([^)]+)\)")]
    private static partial Regex VersionInPackage();

    // The first line that looks like "java.lang.IllegalStateException: message" (also Kotlin/AndroidX types).
    [GeneratedRegex(@"^(?:Caused by: )?(?<type>[a-zA-Z_$][\w$]*(?:\.[\w$]+)+(?:Exception|Error))(?::\s*(?<message>.*))?$", RegexOptions.Multiline)]
    private static partial Regex ExceptionLine();

    [GeneratedRegex(@"signal \d+ \((SIG[A-Z]+)\)")]
    private static partial Regex Signal();
}
