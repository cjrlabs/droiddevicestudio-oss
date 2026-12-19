using System.Collections.Immutable;
using System.Threading.Channels;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Privacy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Adb.Management;

/// <summary>
/// Tracks attached devices from adb and fastboot. All state changes happen on one processing loop fed
/// by a channel: source lists, probe results and timers are all posted there, so there is no locking
/// and no ordering race between plug, unplug, reboots and slow property queries.
/// </summary>
public sealed partial class DeviceManager : IDeviceManager
{
    /// <summary>A device only counts as gone after this delay (cables wobble, USB re-enumerates).</summary>
    public static readonly TimeSpan RemoveDebounce = TimeSpan.FromSeconds(1.5);

    /// <summary>After a reboot command the device must leave within this time, else the reboot was ignored.</summary>
    public static readonly TimeSpan RestartLeaveTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How often a device that waits for its first unlock is asked again.</summary>
    internal static readonly TimeSpan LockedRecheck = TimeSpan.FromSeconds(3);

    /// <summary>How long a rebooting device stays listed as "Restarting" while it is away.</summary>
    public static readonly TimeSpan RestartTimeout = TimeSpan.FromMinutes(3);

    private readonly Func<IReadOnlyList<IDeviceSource>> _createSources;
    private readonly IDeviceProbe _probe;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<Message> _messages = Channel.CreateUnbounded<Message>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _shutdown = new();

    // Loop-owned state.
    private readonly Dictionary<string, Tracked> _tracked = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    private IReadOnlyList<IDeviceSource> _sources = [];
    private ImmutableArray<DeviceSnapshot> _devices = [];
    private Task? _loop;
    private int _started;
    private int _disposed;

    public DeviceManager(IAdbHost host, IAdbShell shell, ICommandRunner runner, ILogger<DeviceManager> logger)
        : this(
            () => [new AdbDeviceSource(host), new FastbootDeviceSource(host, runner, TimeProvider.System)],
            new GetpropProbe(shell),
            TimeProvider.System,
            logger)
    {
    }

    internal DeviceManager(Func<IReadOnlyList<IDeviceSource>> createSources, IDeviceProbe probe, TimeProvider time, ILogger? logger = null)
    {
        _createSources = createSources;
        _probe = probe;
        _time = time;
        _logger = logger ?? NullLogger.Instance;
    }

    public IReadOnlyList<DeviceSnapshot> Devices => _devices;

    public event EventHandler<DeviceChangedEventArgs>? DeviceChanged;

    /// <summary>Call once the adb host is ready (the sources need the server and the tool paths).</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _loop = Task.Run(ProcessAsync);
        _sources = _createSources();
        foreach (var source in _sources)
        {
            source.Updated += update => _messages.Writer.TryWrite(new SourceUpdated(update));
            source.Start();
        }
    }

    public void Refresh(string serial)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        _messages.Writer.TryWrite(new RefreshRequested(serial));
    }

    public Task<bool> ExpectRestartAsync(string serial, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serial);
        var left = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => left.TrySetCanceled(cancellationToken));
        if (!_messages.Writer.TryWrite(new RestartExpected(serial, left)))
        {
            left.TrySetResult(false);
        }

        return left.Task;
    }

    /// <summary>Tests: completes once every message posted before has been handled (timers are registered then).</summary>
    internal Task FlushAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _messages.Writer.TryWrite(new Flush(done));
        return done.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (var source in _sources)
        {
            source.Dispose();
        }

        _messages.Writer.TryComplete();
        await _shutdown.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        _shutdown.Dispose();
    }

    private async Task ProcessAsync()
    {
        await foreach (var message in _messages.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                Handle(message);
            }
#pragma warning disable CA1031 // The loop must survive any single failure (incl. faulty DeviceChanged handlers).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogLoopError(ex);
            }
        }

        foreach (var tracked in _tracked.Values)
        {
            tracked.CancelProbe();
            tracked.Restart?.Left.TrySetResult(false);
        }
    }

    private void Handle(Message message)
    {
        switch (message)
        {
            case SourceUpdated { Update: var update }:
                OnSourceUpdated(update);
                break;

            case RefreshRequested r:
                if (_tracked.TryGetValue(r.Serial, out var refresh) && refresh.Snapshot.State is DeviceState.Ready or DeviceState.Error or DeviceState.Locked)
                {
                    StartProbe(refresh);
                }

                break;

            case RestartExpected r:
                OnRestartExpected(r.Serial, r.Left);
                break;

            case TimerFired t:
                OnTimer(t);
                break;

            case Flush f:
                f.Done.TrySetResult();
                break;

            case ProbeCompleted p:
                if (_tracked.TryGetValue(p.Serial, out var probed) && probed.ProbeGeneration == p.Generation && probed.Present is not null)
                {
                    probed.Snapshot = p.Result.Properties is { } props
                        ? FromProperties(probed.Snapshot, props) with { State = p.Result.Locked ? DeviceState.Locked : DeviceState.Ready }
                        : probed.Snapshot with { State = DeviceState.Error, Error = p.Result.Error };
                    Publish(DeviceChangeKind.Updated, probed.Snapshot);
                    if (probed.Snapshot.State == DeviceState.Locked)
                    {
                        // Nothing tells us about the unlock: look again until it happened.
                        Schedule(LockedRecheck, new TimerFired(TimerKind.LockedRecheck, p.Serial, probed));
                    }
                    LogProbed(new Masked(p.Serial), probed.Snapshot.State, probed.Snapshot.Model, probed.Snapshot.AndroidVersion);
                }

                break;
        }
    }

    private void OnSourceUpdated(SourceUpdate update)
    {
        var listed = update.Devices.GroupBy(d => d.Serial, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var (serial, seen) in listed)
        {
            if (!_tracked.TryGetValue(serial, out var tracked))
            {
                tracked = new Tracked(new DeviceSnapshot
                {
                    Serial = serial,
                    Connection = ConnectionOf(serial),
                    State = DeviceState.Connecting,
                });
                _tracked.Add(serial, tracked);
                _order.Add(serial);
                tracked.Sources[update.Source] = seen;
                Recompute(tracked, isNew: true);
                LogAdded(new Masked(serial), seen.State);
                continue;
            }

            tracked.Sources[update.Source] = seen;
            Recompute(tracked, isNew: false);
        }

        foreach (var tracked in _tracked.Values.ToList())
        {
            if (!listed.ContainsKey(tracked.Snapshot.Serial) && tracked.Sources.Remove(update.Source))
            {
                Recompute(tracked, isNew: false);
            }
        }
    }

    /// <summary>Derives the shown state from what the sources currently list and from a pending reboot.</summary>
    private void Recompute(Tracked tracked, bool isNew)
    {
        var present = tracked.Present;
        var previous = tracked.Snapshot;

        if (tracked.Restart is { } restart)
        {
            var away = present is null || present.Value.State == DeviceState.Offline;
            if (away && !restart.HasLeft)
            {
                restart.HasLeft = true;
                restart.Left.TrySetResult(true);
                restart.Token = new object();
                Schedule(RestartTimeout, new TimerFired(TimerKind.RestartOver, tracked.Snapshot.Serial, restart.Token));
            }

            if (away)
            {
                tracked.CancelProbe();
                tracked.PendingRemoval = null;
                SetState(tracked, DeviceState.Restarting);
                return;
            }

            if (restart.HasLeft)
            {
                // Back after the reboot (in any mode): the placeholder has done its job.
                tracked.Restart = null;
            }
        }

        if (present is null)
        {
            // Gone from every source: decide after the debounce, keep showing the last state meanwhile.
            tracked.CancelProbe();
            if (tracked.PendingRemoval is null)
            {
                tracked.PendingRemoval = new object();
                Schedule(RemoveDebounce, new TimerFired(TimerKind.RemoveConfirmed, tracked.Snapshot.Serial, tracked.PendingRemoval));
            }

            return;
        }

        tracked.PendingRemoval = null;
        var seen = present.Value;
        var snapshot = previous with
        {
            Model = previous.Model ?? seen.Model,
            CodeName = previous.CodeName ?? seen.CodeName,
        };

        if (seen.State == DeviceState.Ready)
        {
            // (Re)authorized or back from a reboot: read the properties; keep known values meanwhile.
            if (previous.State is not (DeviceState.Ready or DeviceState.Connecting or DeviceState.Locked) || isNew)
            {
                tracked.Snapshot = snapshot with { State = DeviceState.Connecting, Error = null };
                Publish(isNew ? DeviceChangeKind.Added : DeviceChangeKind.Updated, tracked.Snapshot);
                StartProbe(tracked);
            }

            return;
        }

        tracked.CancelProbe();
        tracked.Snapshot = snapshot with { State = seen.State, Error = null };
        if (isNew || tracked.Snapshot != previous)
        {
            Publish(isNew ? DeviceChangeKind.Added : DeviceChangeKind.Updated, tracked.Snapshot);
        }
    }

    private void OnRestartExpected(string serial, TaskCompletionSource<bool> left)
    {
        if (!_tracked.TryGetValue(serial, out var tracked) || tracked.Present is null)
        {
            left.TrySetResult(false);
            return;
        }

        tracked.Restart?.Left.TrySetResult(false);
        var restart = new PendingRestart(left) { Token = new object() };
        tracked.Restart = restart;
        Schedule(RestartLeaveTimeout, new TimerFired(TimerKind.RestartNotLeft, serial, restart.Token));
        LogRestartExpected(new Masked(serial));
    }

    private void OnTimer(TimerFired timer)
    {
        if (!_tracked.TryGetValue(timer.Serial, out var tracked))
        {
            return;
        }

        switch (timer.Kind)
        {
            case TimerKind.RemoveConfirmed when tracked.PendingRemoval == timer.Token:
                Remove(tracked);
                break;

            case TimerKind.LockedRecheck when tracked.Snapshot.State == DeviceState.Locked && tracked.Present is not null:
                StartProbe(tracked);
                break;

            case TimerKind.RestartNotLeft when tracked.Restart is { HasLeft: false } restart && restart.Token == timer.Token:
                // The device ignored the reboot. Back to normal; the caller shows a hint.
                tracked.Restart = null;
                restart.Left.TrySetResult(false);
                LogRestartIgnored(new Masked(timer.Serial));
                break;

            case TimerKind.RestartOver when tracked.Restart is { HasLeft: true } over && over.Token == timer.Token:
                // Never came back (powered off, Samsung download mode …).
                tracked.Restart = null;
                if (tracked.Present is null)
                {
                    Remove(tracked);
                }
                else
                {
                    Recompute(tracked, isNew: false);
                }

                break;
        }
    }

    private void Remove(Tracked tracked)
    {
        tracked.CancelProbe();
        _tracked.Remove(tracked.Snapshot.Serial);
        _order.Remove(tracked.Snapshot.Serial);
        Publish(DeviceChangeKind.Removed, tracked.Snapshot);
        LogRemoved(new Masked(tracked.Snapshot.Serial));
    }

    private void SetState(Tracked tracked, DeviceState state)
    {
        if (tracked.Snapshot.State != state)
        {
            tracked.Snapshot = tracked.Snapshot with { State = state, Error = null };
            Publish(DeviceChangeKind.Updated, tracked.Snapshot);
        }
    }

    private void Schedule(TimeSpan delay, TimerFired timer) => _ = FireLaterAsync(delay, timer);

    private async Task FireLaterAsync(TimeSpan delay, TimerFired timer)
    {
        try
        {
            await Task.Delay(delay, _time, _shutdown.Token).ConfigureAwait(false);
            _messages.Writer.TryWrite(timer);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StartProbe(Tracked tracked)
    {
        tracked.CancelProbe();
        var generation = ++tracked.ProbeGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        tracked.ProbeCancellation = cts;
        _ = RunProbeAsync(tracked.Snapshot.Serial, generation, cts);
    }

    /// <summary>Owns <paramref name="cts"/> and disposes it; the loop only ever cancels it.</summary>
    private async Task RunProbeAsync(string serial, int generation, CancellationTokenSource cts)
    {
        ProbeResult result;
        try
        {
            result = await _probe.ProbeAsync(serial, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            cts.Dispose();
            return;
        }
#pragma warning disable CA1031 // Any probe failure becomes an Error state, never an unobserved task exception.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result = new ProbeResult(null, $"{ex.GetType().Name}: {ex.Message}");
        }

        cts.Dispose();
        _messages.Writer.TryWrite(new ProbeCompleted(serial, generation, result));
    }

    internal static DeviceSnapshot FromProperties(DeviceSnapshot current, IReadOnlyDictionary<string, string> props) => current with
    {
        State = DeviceState.Ready,
        Brand = props.Value("ro.product.brand") ?? current.Brand,
        Manufacturer = props.Value("ro.product.manufacturer") ?? current.Manufacturer,
        Model = props.Value("ro.product.model") ?? current.Model,
        MarketName = props.Value("ro.product.marketname") ?? props.Value("ro.product.vendor.marketname") ?? current.MarketName,
        AndroidVersion = props.Value("ro.build.version.release") ?? current.AndroidVersion,
        Sdk = int.TryParse(props.Value("ro.build.version.sdk"), System.Globalization.CultureInfo.InvariantCulture, out var sdk) ? sdk : current.Sdk,
        CodeName = props.Value("ro.product.device") ?? current.CodeName,
        Error = null,
    };

    /// <summary>Wireless debugging serials: "192.168.1.5:5555" or "adb-XYZ._adb-tls-connect._tcp".</summary>
    internal static DeviceConnection ConnectionOf(string serial)
        => serial.Contains("._adb-tls-", StringComparison.Ordinal) || (serial.Contains(':', StringComparison.Ordinal) && serial.Contains('.', StringComparison.Ordinal))
            ? DeviceConnection.Network
            : DeviceConnection.Usb;

    private void Publish(DeviceChangeKind kind, DeviceSnapshot snapshot)
    {
        _devices = [.. _order.Select(s => _tracked[s].Snapshot)];
        DeviceChanged?.Invoke(this, new DeviceChangedEventArgs(kind, snapshot));
    }

    /// <summary>Masks lazily, only when a log entry is actually written.</summary>
    private readonly record struct Masked(string Value)
    {
        public override string ToString() => Redact.Serial(Value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Serial} attached ({State})")]
    private partial void LogAdded(Masked serial, DeviceState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Serial} removed")]
    private partial void LogRemoved(Masked serial);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Serial}: {State}, {Model}, Android {AndroidVersion}")]
    private partial void LogProbed(Masked serial, DeviceState state, string? model, string? androidVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Serial}: reboot expected")]
    private partial void LogRestartExpected(Masked serial);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Device {Serial} did not leave after the reboot command")]
    private partial void LogRestartIgnored(Masked serial);

    [LoggerMessage(Level = LogLevel.Error, Message = "Device manager loop error")]
    private partial void LogLoopError(Exception ex);

    private sealed class Tracked(DeviceSnapshot snapshot)
    {
        public DeviceSnapshot Snapshot { get; set; } = snapshot;

        /// <summary>What each source currently lists for this serial.</summary>
        public Dictionary<DeviceSourceKind, SeenDevice> Sources { get; } = [];

        /// <summary>adb wins over fastboot (a device is never in both at once).</summary>
        public SeenDevice? Present
            => Sources.TryGetValue(DeviceSourceKind.Adb, out var adb) ? adb
            : Sources.TryGetValue(DeviceSourceKind.Fastboot, out var fastboot) ? fastboot
            : null;

        public int ProbeGeneration { get; set; }

        public CancellationTokenSource? ProbeCancellation { get; set; }

        /// <summary>Non-null while a removal is being debounced; identifies that removal.</summary>
        public object? PendingRemoval { get; set; }

        public PendingRestart? Restart { get; set; }

        public void CancelProbe()
        {
            ProbeGeneration++; // invalidates results of running probes
            try
            {
                ProbeCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The probe already finished and disposed its token source.
            }

            ProbeCancellation = null;
        }
    }

    private sealed class PendingRestart(TaskCompletionSource<bool> left)
    {
        public TaskCompletionSource<bool> Left { get; } = left;

        public bool HasLeft { get; set; }

        /// <summary>Identifies the current timer, so an old one cannot end a newer phase.</summary>
        public object Token { get; set; } = new();
    }

    private enum TimerKind
    {
        RemoveConfirmed,
        RestartNotLeft,
        RestartOver,
        LockedRecheck,
    }

    private abstract record Message;

    private sealed record SourceUpdated(SourceUpdate Update) : Message;

    private sealed record RefreshRequested(string Serial) : Message;

    private sealed record RestartExpected(string Serial, TaskCompletionSource<bool> Left) : Message;

    private sealed record TimerFired(TimerKind Kind, string Serial, object Token) : Message;

    private sealed record ProbeCompleted(string Serial, int Generation, ProbeResult Result) : Message;

    private sealed record Flush(TaskCompletionSource Done) : Message;
}
