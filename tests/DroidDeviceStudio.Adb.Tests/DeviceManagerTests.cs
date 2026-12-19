using System.Collections.Concurrent;
using DroidDeviceStudio.Adb.Management;
using DroidDeviceStudio.Core.Devices;
using Microsoft.Extensions.Time.Testing;

namespace DroidDeviceStudio.Adb.Tests;

public sealed class DeviceManagerTests : IAsyncDisposable
{
    private const string Serial = "R5CW1234566Y";

    private readonly FakeSource _adb = new(DeviceSourceKind.Adb);
    private readonly FakeSource _fastboot = new(DeviceSourceKind.Fastboot);
    private readonly FakeProbe _probe = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<DeviceChangedEventArgs> _events = new();
    private readonly DeviceManager _manager;

    public DeviceManagerTests()
    {
        _manager = new DeviceManager(() => [_adb, _fastboot], _probe, _time);
        _manager.DeviceChanged += (_, e) => _events.Enqueue(e);
        _manager.Start();
    }

    public ValueTask DisposeAsync() => _manager.DisposeAsync();

    private DeviceSnapshot? Current => _manager.Devices.SingleOrDefault(d => d.Serial == Serial);

    private async Task AdvanceAsync(TimeSpan by)
    {
        await _manager.FlushAsync();
        _time.Advance(by);
        await _manager.FlushAsync();
    }

    private async Task ListAsync(FakeSource source, params SeenDevice[] devices)
    {
        source.Publish(devices);
        await _manager.FlushAsync();
    }

    [Fact]
    public async Task Ready_device_is_added_then_filled_from_getprop()
    {
        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Ready, "SM F721B", "b4q"));
        Assert.Equal(DeviceState.Connecting, Assert.Single(_events).Device.State);

        await _probe.CompleteAsync(Serial, Props("SM-F721B", "16"));
        await _manager.FlushAsync();

        var device = Assert.IsType<DeviceSnapshot>(Current);
        Assert.Equal(DeviceState.Ready, device.State);
        Assert.Equal("SM-F721B", device.Model);
        Assert.Equal("16", device.AndroidVersion);
        Assert.Equal(36, device.Sdk);
        Assert.Equal(DeviceConnection.Usb, device.Connection);
    }

    [Fact]
    public async Task Unauthorized_shows_the_model_from_adb_and_probes_once_allowed()
    {
        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Unauthorized));
        Assert.Equal(DeviceState.Unauthorized, Current!.State);
        Assert.Equal(0, _probe.Calls);

        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Ready));
        Assert.Equal(DeviceState.Connecting, Current!.State);
        Assert.Equal(1, _probe.Calls);
    }

    [Fact]
    public async Task Removal_is_debounced_and_a_quick_replug_keeps_the_device()
    {
        await ReadyAsync();
        _events.Clear();

        await ListAsync(_adb);
        await AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.NotNull(Current);

        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Ready));
        await AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(Current);
        Assert.DoesNotContain(_events, e => e.Kind == DeviceChangeKind.Removed);
    }

    [Fact]
    public async Task Removal_is_reported_after_the_debounce()
    {
        await ReadyAsync();

        await ListAsync(_adb);
        await AdvanceAsync(DeviceManager.RemoveDebounce);

        Assert.Null(Current);
        Assert.Equal(DeviceChangeKind.Removed, _events.Last().Kind);
    }

    [Fact]
    public async Task Reboot_keeps_the_device_as_restarting_until_it_is_back()
    {
        await ReadyAsync();
        var left = _manager.ExpectRestartAsync(Serial, TestContext.Current.CancellationToken);

        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Offline));
        Assert.True(await left);
        Assert.Equal(DeviceState.Restarting, Current!.State);

        await ListAsync(_adb);
        await AdvanceAsync(TimeSpan.FromSeconds(40));
        Assert.Equal(DeviceState.Restarting, Current!.State);

        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Ready));
        await _probe.CompleteAsync(Serial, Props("SM-F721B", "16"));
        await _manager.FlushAsync();
        Assert.Equal(DeviceState.Ready, Current!.State);
        Assert.Equal("SM-F721B", Current.Model);
        Assert.DoesNotContain(_events, e => e.Kind == DeviceChangeKind.Removed);
    }

    [Fact]
    public async Task Reboot_into_the_bootloader_ends_as_fastboot()
    {
        await ReadyAsync();
        var left = _manager.ExpectRestartAsync(Serial, TestContext.Current.CancellationToken);

        await ListAsync(_adb);
        Assert.True(await left);
        await ListAsync(_fastboot, new SeenDevice(Serial, DeviceState.Fastboot));

        Assert.Equal(DeviceState.Fastboot, Current!.State);
        Assert.Equal("SM-F721B", Current.Model);
    }

    [Fact]
    public async Task Ignored_reboot_returns_false_after_the_leave_timeout()
    {
        await ReadyAsync();
        var left = _manager.ExpectRestartAsync(Serial, TestContext.Current.CancellationToken);

        await AdvanceAsync(DeviceManager.RestartLeaveTimeout);

        Assert.False(await left);
        Assert.Equal(DeviceState.Ready, Current!.State);
    }

    [Fact]
    public async Task Device_that_never_comes_back_is_removed_after_the_restart_timeout()
    {
        await ReadyAsync();
        var left = _manager.ExpectRestartAsync(Serial, TestContext.Current.CancellationToken);
        await ListAsync(_adb);
        Assert.True(await left);

        await AdvanceAsync(DeviceManager.RestartTimeout);

        Assert.Null(Current);
    }

    [Fact]
    public async Task Probe_failure_becomes_an_error_state_and_refresh_retries()
    {
        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Ready));
        await _probe.CompleteAsync(Serial, null);
        await _manager.FlushAsync();
        Assert.Equal(DeviceState.Error, Current!.State);
        Assert.NotNull(Current.Error);

        _manager.Refresh(Serial);
        await _manager.FlushAsync();
        Assert.Equal(2, _probe.Calls);
    }

    [Fact]
    public async Task Wireless_serials_are_network_connections()
    {
        await ListAsync(_adb, new SeenDevice("192.168.1.20:5555", DeviceState.Unauthorized), new SeenDevice("adb-R5CW._adb-tls-connect._tcp", DeviceState.Offline));

        Assert.All(_manager.Devices, d => Assert.Equal(DeviceConnection.Network, d.Connection));
    }

    [Theory]
    [InlineData("R5CW1234566Y\tfastboot\r\n", 1)]
    [InlineData("28021FDH2000Q8\tfastbootd\n", 1)]
    [InlineData("", 0)]
    [InlineData("< waiting for any device >\n", 0)]
    public void Parses_fastboot_devices(string output, int count)
        => Assert.Equal(count, FastbootDeviceSource.Parse(output).Count);

    private async Task ReadyAsync()
    {
        await ListAsync(_adb, new SeenDevice(Serial, DeviceState.Ready));
        await _probe.CompleteAsync(Serial, Props("SM-F721B", "16"));
        await _manager.FlushAsync();
        Assert.Equal(DeviceState.Ready, Current!.State);
    }

    private static Dictionary<string, string> Props(string model, string release) => new()
    {
        ["ro.product.model"] = model,
        ["ro.product.brand"] = "samsung",
        ["ro.build.version.release"] = release,
        ["ro.build.version.sdk"] = "36",
    };

    private sealed class FakeSource(DeviceSourceKind kind) : IDeviceSource
    {
        public event Action<SourceUpdate>? Updated;

        public void Publish(SeenDevice[] devices) => Updated?.Invoke(new SourceUpdate(kind, devices));

        public void Start()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Each probe waits until the test completes it, so the order of results is under control.</summary>
    private sealed class FakeProbe : IDeviceProbe
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<ProbeResult>> _pending = new();
        private int _calls;

        public int Calls => _calls;

        public Task<ProbeResult> ProbeAsync(string serial, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            var tcs = new TaskCompletionSource<ProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[serial] = tcs;
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return tcs.Task;
        }

        public async Task CompleteAsync(string serial, IReadOnlyDictionary<string, string>? props)
        {
            for (var i = 0; i < 200 && !_pending.ContainsKey(serial); i++)
            {
                await Task.Delay(10);
            }

            Assert.True(_pending.TryRemove(serial, out var tcs), "no probe running");
            tcs.TrySetResult(props is null ? new ProbeResult(null, "boom") : new ProbeResult(props));

            // The result is posted from the probe's continuation; give it a moment to reach the channel.
            await Task.Delay(20);
        }
    }
}
