using System.Diagnostics;
using System.Text;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Privacy;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Adb.Commands;

/// <summary>
/// Runs child processes with redirected, UTF-8 decoded output.
/// <para>
/// The command is done when the <b>process</b> exits, not when its output pipes close: a command that
/// starts the adb server leaves the daemon running with inherited copies of our pipe handles, so the
/// pipes would stay open until the daemon stops (docs/spikes/adb-aot.md). After the exit the output is
/// drained for <see cref="OutputDrainTimeout"/> at most.
/// </para>
/// </summary>
public sealed partial class ProcessCommandRunner(ICommandLog commandLog, ILogger<ProcessCommandRunner> logger) : ICommandRunner
{
    /// <summary>Output kept per command in the command log; the caller still gets everything.</summary>
    internal const int MaxRecordedChars = 256 * 1024;

    internal static TimeSpan OutputDrainTimeout { get; set; } = TimeSpan.FromMilliseconds(500);

    public async Task<CommandResult> RunAsync(CommandRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var startInfo = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in request.Environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[name] = value;
        }

        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        var output = new StringBuilder();
        var errorOutput = new StringBuilder();
        int? exitCode = null;
        Exception? failure = null;

        using var timeout = request.Timeout is { } limit ? new CancellationTokenSource(limit) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            using var process = new Process { StartInfo = startInfo };
            process.Start();
            request.Started?.Invoke(process.Id);

            var readOutput = PumpAsync(process.StandardOutput, output);
            var readError = PumpAsync(process.StandardError, errorOutput);

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (request.CloseWindowFirst && await TryCloseAsync(process).ConfigureAwait(false))
                {
                    exitCode = process.ExitCode;
                    throw;
                }

                // Only this process: a tree kill would also stop an adb server it started.
                TryKill(process);
                if (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    throw new CommandTimeoutException(request.CommandLine, request.Timeout!.Value);
                }

                throw;
            }

            exitCode = process.ExitCode;
            await Task.WhenAny(Task.WhenAll(readOutput, readError), Task.Delay(OutputDrainTimeout, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            stopwatch.Stop();
            Record(request, startedAt, stopwatch.Elapsed, exitCode, Snapshot(output), Snapshot(errorOutput), failure);
        }

        return new CommandResult(exitCode.Value, Snapshot(output), Snapshot(errorOutput), stopwatch.Elapsed);
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder target)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (target)
                {
                    target.Append(buffer, 0, read);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The pipe was closed under us after the drain timeout; what we have is the result.
        }
    }

    private static string Snapshot(StringBuilder builder)
    {
        lock (builder)
        {
            return builder.ToString();
        }
    }

    /// <summary>Like clicking the window's close button; true when the program ended within the grace period.</summary>
    private static async Task<bool> TryCloseAsync(Process process)
    {
        try
        {
            if (!process.CloseMainWindow())
            {
                return false;
            }

            using var grace = new CancellationTokenSource(CommandRequest.CloseGracePeriod);
            await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: false);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    private void Record(CommandRequest request, DateTimeOffset startedAt, TimeSpan duration, int? exitCode, string output, string errorOutput, Exception? failure)
    {
        if (request.Quiet && failure is null)
        {
            return;
        }

        var truncated = output.Length > MaxRecordedChars || errorOutput.Length > MaxRecordedChars;
        commandLog.Add(new CommandRecord(
            CommandKind.Process,
            request.CommandLine,
            request.Serial,
            startedAt,
            duration,
            exitCode,
            Truncate(output),
            Truncate(errorOutput),
            truncated,
            failure is null ? null : $"{failure.GetType().Name}: {failure.Message}"));

        // The log file gets neither the output nor the full serial number.
        var commandLine = request.Serial is { Length: > 0 } serial
            ? request.CommandLine.Replace(serial, Redact.Serial(serial), StringComparison.Ordinal)
            : request.CommandLine;
        if (failure is null)
        {
            LogRan(logger, commandLine, exitCode, (long)duration.TotalMilliseconds);
        }
        else
        {
            LogFailed(logger, commandLine, (long)duration.TotalMilliseconds, failure.GetType().Name);
        }
    }

    private static string Truncate(string text) => text.Length <= MaxRecordedChars ? text : text[..MaxRecordedChars];

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ran {CommandLine} -> {ExitCode} in {DurationMs} ms")]
    private static partial void LogRan(ILogger logger, string commandLine, int? exitCode, long durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{CommandLine} failed after {DurationMs} ms: {ErrorType}")]
    private static partial void LogFailed(ILogger logger, string commandLine, long durationMs, string errorType);
}
