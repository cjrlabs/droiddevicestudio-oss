using System.Globalization;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Diagnostics;

public enum LogLevel
{
    Verbose,
    Debug,
    Info,
    Warning,
    Error,
    Fatal,
}

/// <summary>One logcat line in <c>-v threadtime</c> format. Continuation lines become their own entries with the same header.</summary>
public sealed record LogEntry(DateTime? Time, int Pid, int Tid, LogLevel Level, string Tag, string Message)
{
    /// <summary>The raw line as logcat printed it (export, Ctrl+C).</summary>
    public required string Raw { get; init; }

    public bool IsProblem => Level >= LogLevel.Error;

    public bool IsWarning => Level == LogLevel.Warning;
}

public static partial class Logcat
{
    /// <summary>"11-23 11:04:38.097  1234  5678 I Tag     : message". Lines that don't match (dividers) are kept as Info.</summary>
    public static LogEntry Parse(string line, int year)
    {
        ArgumentNullException.ThrowIfNull(line);
        var match = Threadtime().Match(line);
        if (!match.Success)
        {
            return new LogEntry(null, 0, 0, LogLevel.Info, "", line) { Raw = line };
        }

        DateTime? time = DateTime.TryParseExact(
            $"{year}-{match.Groups["date"].Value} {match.Groups["time"].Value}",
            "yyyy-MM-dd HH:mm:ss.fff",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed) ? parsed : null;

        var level = match.Groups["level"].Value[0] switch
        {
            'V' => LogLevel.Verbose,
            'D' => LogLevel.Debug,
            'W' => LogLevel.Warning,
            'E' => LogLevel.Error,
            'F' or 'A' => LogLevel.Fatal,
            _ => LogLevel.Info,
        };

        return new LogEntry(
            time,
            int.Parse(match.Groups["pid"].ValueSpan, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["tid"].ValueSpan, CultureInfo.InvariantCulture),
            level,
            match.Groups["tag"].Value.TrimEnd(),
            match.Groups["message"].Value)
        { Raw = line };
    }

    [GeneratedRegex(@"^(?<date>\d{2}-\d{2}) (?<time>\d{2}:\d{2}:\d{2}\.\d{3})\s+(?<pid>\d+)\s+(?<tid>\d+) (?<level>[VDIWEFA]) (?<tag>.*?)\s*: (?<message>.*)$")]
    private static partial Regex Threadtime();
}
