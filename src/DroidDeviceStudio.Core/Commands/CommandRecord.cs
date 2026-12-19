namespace DroidDeviceStudio.Core.Commands;

/// <summary>How a command reached the device.</summary>
public enum CommandKind
{
    /// <summary>A child process (adb.exe, fastboot.exe).</summary>
    Process,

    /// <summary>A request over the adb server socket (shell, sync, host services).</summary>
    AdbProtocol,
}

/// <summary>
/// One executed command as "Show details" and the expert console present it. Holds the raw output,
/// which can contain IMEIs or serial numbers: it stays in memory and never goes to the log files.
/// </summary>
/// <param name="Serial">Device the command ran against, or null for host commands.</param>
/// <param name="ExitCode">Process exit code; null for protocol requests and for commands that never finished.</param>
/// <param name="Error">Exception text when the command failed before producing an exit code.</param>
public sealed record CommandRecord(
    CommandKind Kind,
    string CommandLine,
    string? Serial,
    DateTimeOffset StartedAt,
    TimeSpan Duration,
    int? ExitCode,
    string Output,
    string ErrorOutput,
    bool OutputTruncated,
    string? Error)
{
    public bool Succeeded => Error is null && ExitCode is null or 0;
}
