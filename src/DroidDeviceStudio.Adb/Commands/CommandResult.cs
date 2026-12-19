namespace DroidDeviceStudio.Adb.Commands;

public sealed record CommandResult(int ExitCode, string Output, string ErrorOutput, TimeSpan Duration)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>The process did not finish within <see cref="CommandRequest.Timeout"/> and was stopped.</summary>
public sealed class CommandTimeoutException(string commandLine, TimeSpan timeout)
    : TimeoutException($"'{commandLine}' did not finish within {timeout.TotalSeconds:0.#} s.")
{
    public string CommandLine { get; } = commandLine;
}
