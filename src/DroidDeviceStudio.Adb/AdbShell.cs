using System.Diagnostics;
using System.Text;
using AdvancedSharpAdbClient;
using AdvancedSharpAdbClient.Exceptions;
using AdvancedSharpAdbClient.Models;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Commands;

namespace DroidDeviceStudio.Adb;

public sealed record ShellResult(string Output, TimeSpan Duration);

/// <summary>Where a reboot goes. Not every mode exists on every device (Download: Samsung only).</summary>
public enum RebootTarget
{
    System,
    Recovery,
    Bootloader,

    /// <summary>Samsung Download mode (Odin).</summary>
    Download,

    PowerOff,
}

/// <summary>
/// Shell commands and device services over the adb protocol. Like <see cref="ICommandRunner"/> for processes,
/// every request lands in the <see cref="ICommandLog"/> so "Show details" can list it.
/// </summary>
public interface IAdbShell
{
    Task<ShellResult> RunAsync(string serial, string command, CancellationToken cancellationToken, TimeSpan? timeout = null);

    /// <summary>Streams the output line by line (logcat). The log records the command when the stream ends.</summary>
    IAsyncEnumerable<string> StreamAsync(string serial, string command, CancellationToken cancellationToken);

    Task RebootAsync(string serial, RebootTarget target, CancellationToken cancellationToken);

    /// <summary>
    /// Copies <paramref name="source"/> to the device over the adb sync protocol (no adb.exe, so Windows paths with
    /// umlauts don't matter). <paramref name="progress"/> gets the bytes sent so far. <paramref name="modified"/> becomes
    /// the file's modification time on the device (default: now), so copied photos keep their date.
    /// </summary>
    Task PushAsync(string serial, Stream source, string remotePath, IProgress<long>? progress, CancellationToken cancellationToken, DateTimeOffset? modified = null);

    /// <summary>Copies a device file into <paramref name="target"/>. <paramref name="progress"/> gets the bytes received so far.</summary>
    Task PullAsync(string serial, string remotePath, Stream target, IProgress<long>? progress, CancellationToken cancellationToken);
}

public sealed class AdbShell(IAdbHost host, ICommandLog log) : IAdbShell
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public async Task<ShellResult> RunAsync(string serial, string command, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var limit = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        var output = new StringBuilder();
        Exception? failure = null;
        try
        {
            await foreach (var line in host.Client.ExecuteRemoteEnumerableAsync(command, Device(serial), Encoding.UTF8, linked.Token).ConfigureAwait(false))
            {
                output.Append(line).Append('\n');
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            failure = new CommandTimeoutException("adb shell " + command, timeout ?? DefaultTimeout);
            throw failure;
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            Record("shell:" + command, serial, startedAt, stopwatch.Elapsed, output.ToString(), failure);
        }

        return new ShellResult(output.ToString(), stopwatch.Elapsed);
    }

    public async IAsyncEnumerable<string> StreamAsync(string serial, string command, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        var lines = 0;
        try
        {
            await foreach (var line in host.Client.ExecuteRemoteEnumerableAsync(command, Device(serial), Encoding.UTF8, cancellationToken).ConfigureAwait(false))
            {
                lines++;
                yield return line;
            }
        }
        finally
        {
            // A stream is not worth keeping in memory twice: record only how much came through.
            Record("shell:" + command, serial, startedAt, stopwatch.Elapsed, $"({lines} lines streamed)", null);
        }
    }

    public async Task RebootAsync(string serial, RebootTarget target, CancellationToken cancellationToken)
    {
        var into = target switch
        {
            RebootTarget.System => "",
            RebootTarget.Recovery => "recovery",
            RebootTarget.Bootloader => "bootloader",
            RebootTarget.Download => "download",
            RebootTarget.PowerOff => null,
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

        if (into is null)
        {
            // There is no "reboot:" service for power off; adbd may drop the connection before answering.
            try
            {
                await RunAsync(serial, "reboot -p", cancellationToken, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or AdbException or CommandTimeoutException)
            {
            }

            return;
        }

        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        Exception? failure = null;
        try
        {
            await host.Client.RebootAsync(into, Device(serial), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            Record("reboot:" + into, serial, startedAt, stopwatch.Elapsed, "", failure);
        }
    }

    public Task PushAsync(string serial, Stream source, string remotePath, IProgress<long>? progress, CancellationToken cancellationToken, DateTimeOffset? modified = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return SyncAsync($"sync:push {remotePath}", serial, async sync =>
        {
            await sync.PushAsync(source, remotePath, UnixFileStatus.DefaultFileMode, modified ?? DateTimeOffset.Now,
                progress is null ? null : (SyncProgressChangedEventArgs e) => progress.Report((long)e.ReceivedBytesSize), false, cancellationToken).ConfigureAwait(false);
            return source.CanSeek ? $"{source.Length} bytes" : "done";
        }, cancellationToken);
    }

    public Task PullAsync(string serial, string remotePath, Stream target, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return SyncAsync($"sync:pull {remotePath}", serial, async sync =>
        {
            await sync.PullAsync(remotePath, target,
                progress is null ? null : (SyncProgressChangedEventArgs e) => progress.Report((long)e.ReceivedBytesSize), false, cancellationToken).ConfigureAwait(false);
            return target.CanSeek ? $"{target.Length} bytes" : "done";
        }, cancellationToken);
    }

    private async Task SyncAsync(string command, string serial, Func<SyncService, Task<string>> transfer, CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        var output = "";
        Exception? failure = null;
        try
        {
            // The constructor connects synchronously; keep that off the UI thread.
            using var sync = await Task.Run(() => new SyncService(host.Client, Device(serial)), cancellationToken).ConfigureAwait(false);
            output = await transfer(sync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            Record(command, serial, startedAt, stopwatch.Elapsed, output, failure);
        }
    }

    private static DeviceData Device(string serial) => new() { Serial = serial, State = AdvancedSharpAdbClient.Models.DeviceState.Online };

    private void Record(string command, string serial, DateTimeOffset startedAt, TimeSpan duration, string output, Exception? failure)
    {
        var truncated = output.Length > ProcessCommandRunner.MaxRecordedChars;
        log.Add(new CommandRecord(
            CommandKind.AdbProtocol,
            command,
            serial,
            startedAt,
            duration,
            ExitCode: null,
            truncated ? output[..ProcessCommandRunner.MaxRecordedChars] : output,
            "",
            truncated,
            failure is null ? null : $"{failure.GetType().Name}: {failure.Message}"));
    }
}
