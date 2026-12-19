using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Adb.Scrcpy;
using DroidDeviceStudio.Core.Mirroring;

namespace DroidDeviceStudio.Device;

/// <summary>How the mirror ended, and the window's last normal position (to open it there next time).</summary>
public sealed record MirrorResult(MirrorEnd End, WindowBounds? Window);

/// <summary>scrcpy stopped with an error; <see cref="Exception.Message"/> is its own reason, if it printed one.</summary>
public sealed class MirrorFailedException(string message) : Exception(message);

public interface IMirrorService
{
    /// <summary>scrcpy is downloaded; otherwise the first start downloads it (about 11 MB).</summary>
    bool IsReady { get; }

    /// <summary>Downloads scrcpy if needed. Progress is 0..1.</summary>
    Task PrepareAsync(IProgress<double>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the mirror window and returns when it is closed. Cancelling closes the window the friendly way, so a
    /// recording is written to the end.
    /// </summary>
    /// <exception cref="MirrorFailedException">scrcpy could not start or stopped with an error.</exception>
    Task<MirrorResult> RunAsync(string serial, MirrorOptions options, CancellationToken cancellationToken);

    /// <summary>The device's screens that are on (empty when scrcpy isn't downloaded yet or doesn't answer).</summary>
    Task<IReadOnlyList<MirrorDisplay>> ListDisplaysAsync(string serial, CancellationToken cancellationToken);
}

/// <summary>
/// The mirror window is scrcpy's own (mouse, keyboard, clipboard and recording included). It runs with our adb.exe,
/// so the adb server stays the one the app started.
/// </summary>
public sealed class MirrorService(IScrcpyProvider scrcpy, IPlatformToolsProvider tools, ICommandRunner runner, IWindowTracker windows) : IMirrorService
{
    public bool IsReady => scrcpy.Find() is not null;

    public Task PrepareAsync(IProgress<double>? progress, CancellationToken cancellationToken)
        => scrcpy.InstallAsync(progress, cancellationToken);

    private static readonly TimeSpan TrackInterval = TimeSpan.FromMilliseconds(500);

    public async Task<IReadOnlyList<MirrorDisplay>> ListDisplaysAsync(string serial, CancellationToken cancellationToken)
    {
        if (scrcpy.Find() is not { } location || tools.Find()?.AdbPath is not { } adb)
        {
            return [];
        }

        var request = new CommandRequest(
            location.ExePath,
            ScrcpyArguments.ListDisplays(serial),
            serial,
            Timeout: ListTimeout,
            Environment: new Dictionary<string, string> { ["ADB"] = adb });
        var result = await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        return ScrcpyArguments.ParseDisplays(result.Output + "\n" + result.ErrorOutput);
    }

    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(20);

    public async Task<MirrorResult> RunAsync(string serial, MirrorOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        // A saved position on a monitor that is gone would open the window out of reach.
        if (options.Window is { } saved && !windows.IsOnScreen(saved))
        {
            options = options with { Window = null };
        }

        var exe = (await scrcpy.InstallAsync(null, cancellationToken).ConfigureAwait(false)).ExePath;
        var adb = tools.Find()?.AdbPath ?? throw new InvalidOperationException("adb is not ready.");
        if (options.RecordPath is { } record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        }

        var processId = 0;
        var request = new CommandRequest(
            exe,
            ScrcpyArguments.Build(serial, options),
            serial,
            Environment: new Dictionary<string, string> { ["ADB"] = adb },
            CloseWindowFirst: true,
            Started: pid => Volatile.Write(ref processId, pid));

        // Follow the window while it is open; the last normal position is where the user left it.
        WindowBounds? last = null;
        using var tracking = new CancellationTokenSource();
        var track = Task.Run(
            async () =>
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(TrackInterval, tracking.Token).ConfigureAwait(false);
                        if (Volatile.Read(ref processId) is > 0 and var pid && windows.Read(pid) is { } bounds)
                        {
                            Volatile.Write(ref last, bounds);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            },
            CancellationToken.None);

        MirrorEnd end;
        CommandResult? result = null;
        try
        {
            result = await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
            end = ScrcpyArguments.Classify(result.ExitCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            end = MirrorEnd.Closed;
        }
        finally
        {
            await tracking.CancelAsync().ConfigureAwait(false);
            await track.ConfigureAwait(false);
        }

        return end == MirrorEnd.Failed
            ? throw new MirrorFailedException(ScrcpyArguments.LastError(result!.ErrorOutput + "\n" + result.Output) ?? $"scrcpy exit {result.ExitCode}")
            : new MirrorResult(end, Volatile.Read(ref last));
    }
}
