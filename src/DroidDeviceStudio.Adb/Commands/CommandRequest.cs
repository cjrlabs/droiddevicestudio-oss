namespace DroidDeviceStudio.Adb.Commands;

/// <summary>A child process to run through <see cref="ICommandRunner"/>.</summary>
/// <param name="FileName">Full path of the executable (bundled adb.exe / fastboot.exe).</param>
/// <param name="Arguments">Passed one by one (no shell quoting needed).</param>
/// <param name="Serial">Device the command targets, for the command log; null for host commands.</param>
/// <param name="Timeout">Null = no timeout (cancellation token only).</param>
/// <param name="Quiet">Polling commands (fastboot devices every 2 s): recorded only when they fail.</param>
/// <param name="Environment">Extra environment variables for the process (e.g. ADB for scrcpy).</param>
/// <param name="CloseWindowFirst">
/// Programs with a window (scrcpy): on cancel, ask the window to close and give the program
/// <see cref="CommandRequest.CloseGracePeriod"/> to finish (a recording gets written to the end) before it is stopped.
/// </param>
/// <param name="Started">Called with the process ID right after the start (to follow its window).</param>
public sealed record CommandRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string? Serial = null,
    TimeSpan? Timeout = null,
    bool Quiet = false,
    IReadOnlyDictionary<string, string>? Environment = null,
    bool CloseWindowFirst = false,
    Action<int>? Started = null)
{
    public static TimeSpan CloseGracePeriod { get; } = TimeSpan.FromSeconds(5);

    public string CommandLine => string.Join(' ', [Path.GetFileName(FileName), .. Arguments.Select(Quote)]);

    private static string Quote(string argument)
        => argument.Length == 0 || argument.Any(c => char.IsWhiteSpace(c) || c == '"')
            ? "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : argument;
}
