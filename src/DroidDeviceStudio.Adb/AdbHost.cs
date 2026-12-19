using System.Net;
using AdvancedSharpAdbClient;
using AdvancedSharpAdbClient.Models;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Adb;

public enum AdbHostState
{
    NotStarted,

    /// <summary>First start: platform-tools are being downloaded (see <see cref="IAdbHost.DownloadProgress"/>).</summary>
    DownloadingTools,

    StartingServer,

    Ready,

    /// <summary>See <see cref="IAdbHost.LastError"/>; <see cref="IAdbHost.StartAsync"/> may be called again.</summary>
    Failed,
}

/// <summary>Owns the platform-tools and the local adb server. One per app; devices are addressed by serial.</summary>
public interface IAdbHost
{
    AdbHostState State { get; }

    /// <summary>0..1 while <see cref="AdbHostState.DownloadingTools"/>.</summary>
    double DownloadProgress { get; }

    Exception? LastError { get; }

    /// <summary>Raised on any thread.</summary>
    event EventHandler? StateChanged;

    /// <summary>Valid once <see cref="State"/> is <see cref="AdbHostState.Ready"/>.</summary>
    PlatformToolsLocation Tools { get; }

    /// <summary>Valid once <see cref="State"/> is <see cref="AdbHostState.Ready"/>.</summary>
    IAdbClient Client { get; }

    /// <summary>Downloads the tools if needed and starts the server. Safe to call again after a failure.</summary>
    Task StartAsync(CancellationToken cancellationToken);
}

public sealed partial class AdbHost(IPlatformToolsProvider tools, ICommandRunner runner, ILogger<AdbHost> logger) : IAdbHost, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PlatformToolsLocation? _tools;
    private AdbClient? _client;

    public AdbHostState State { get; private set; }

    public double DownloadProgress { get; private set; }

    public Exception? LastError { get; private set; }

    public event EventHandler? StateChanged;

    public PlatformToolsLocation Tools => _tools ?? throw new InvalidOperationException("adb is not ready yet.");

    public IAdbClient Client => _client ?? throw new InvalidOperationException("adb is not ready yet.");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == AdbHostState.Ready)
            {
                return;
            }

            LastError = null;
            var location = tools.Find();
            if (location is null)
            {
                DownloadProgress = 0;
                SetState(AdbHostState.DownloadingTools);
                var progress = new Progress(this);
                location = await tools.InstallAsync(progress, cancellationToken).ConfigureAwait(false);
            }

            SetState(AdbHostState.StartingServer);

            // Never kill a server another tool (Android Studio, scrcpy) runs: same protocol, it serves us too.
            var server = new AdbServer(
                new IPEndPoint(IPAddress.Loopback, AdbClient.AdbServerPort),
                endPoint => new AdbSocket(endPoint),
                path => new RunnerAdbCommandLineClient(path, runner));
            var result = await server.StartServerAsync(location.AdbPath, restartServerIfNewer: false, cancellationToken).ConfigureAwait(false);
            LogServer(logger, result, location.Version);

            _tools = location;
            _client = new AdbClient();
            SetState(AdbHostState.Ready);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex;
            LogFailed(logger, ex);
            SetState(AdbHostState.Failed);
            throw;
        }
        catch (OperationCanceledException)
        {
            SetState(AdbHostState.NotStarted);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private void SetState(AdbHostState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "adb server: {Result} (platform-tools {Version})")]
    private static partial void LogServer(ILogger logger, StartServerResult result, string version);

    [LoggerMessage(Level = LogLevel.Error, Message = "adb could not be started")]
    private static partial void LogFailed(ILogger logger, Exception ex);

    private sealed class Progress(AdbHost host) : IProgress<double>
    {
        private int _lastPercent = -1;

        public void Report(double value)
        {
            host.DownloadProgress = value;
            var percent = (int)(value * 100);
            if (percent != _lastPercent)
            {
                _lastPercent = percent;
                host.StateChanged?.Invoke(host, EventArgs.Empty);
            }
        }
    }
}
