using AdvancedSharpAdbClient;

namespace DroidDeviceStudio.Adb.Commands;

/// <summary>
/// Makes AdvancedSharpAdbClient start adb.exe through <see cref="ICommandRunner"/> instead of its own
/// Process.Start, so server starts and version checks show up in "Show details".
/// Use with <c>new AdbServer(endPoint, socketFactory, path => new RunnerAdbCommandLineClient(path, runner))</c>.
/// </summary>
public sealed class RunnerAdbCommandLineClient(string adbPath, ICommandRunner runner)
    : AdbCommandLineClient(adbPath, isForce: false, logger: null)
{
    /// <summary>adb start-server returns once the daemon is up; 30 s covers a slow first start.</summary>
    internal static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(30);

    protected override int RunProcess(string filename, string command, ICollection<string>? errorOutput, ICollection<string>? standardOutput, int timeout)
        => RunProcessAsync(filename, command, errorOutput, standardOutput, CancellationToken.None).GetAwaiter().GetResult();

    protected override async Task<int> RunProcessAsync(string filename, string command, ICollection<string>? errorOutput, ICollection<string>? standardOutput, CancellationToken cancellationToken = default)
    {
        var arguments = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = await runner.RunAsync(new CommandRequest(filename, arguments, Timeout: ProcessTimeout), cancellationToken).ConfigureAwait(false);
        AddLines(standardOutput, result.Output);
        AddLines(errorOutput, result.ErrorOutput);
        return result.ExitCode;
    }

    private static void AddLines(ICollection<string>? target, string text)
    {
        if (target is null)
        {
            return;
        }

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length > 0)
            {
                target.Add(trimmed);
            }
        }
    }
}
