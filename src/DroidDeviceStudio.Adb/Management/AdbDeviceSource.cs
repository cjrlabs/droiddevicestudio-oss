using AdvancedSharpAdbClient;
using AdvancedSharpAdbClient.Models;
using CoreState = DroidDeviceStudio.Core.Devices.DeviceState;
using LibState = AdvancedSharpAdbClient.Models.DeviceState;

namespace DroidDeviceStudio.Adb.Management;

/// <summary>
/// adb's <c>host:track-devices-l</c> through AdvancedSharpAdbClient's <see cref="DeviceMonitor"/>.
/// Every notification carries the full list, which is forwarded as is.
/// </summary>
internal sealed class AdbDeviceSource(IAdbHost host) : IDeviceSource
{
    private DeviceMonitor? _monitor;
    private int _disposed;

    public event Action<SourceUpdate>? Updated;

    public void Start()
    {
        _monitor = new DeviceMonitor(new AdbSocket(host.Client.EndPoint));
        _monitor.DeviceNotified += OnNotified;
        _ = _monitor.StartAsync();
    }

    private void OnNotified(object? sender, DeviceDataNotifyEventArgs e)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        Updated?.Invoke(new SourceUpdate(DeviceSourceKind.Adb, [.. e.Devices.Where(d => !string.IsNullOrEmpty(d.Serial)).Select(Map)]));
    }

    internal static SeenDevice Map(DeviceData device) => new(
        device.Serial,
        MapState(device.State),
        string.IsNullOrEmpty(device.Model) ? null : device.Model.Replace('_', ' '),
        string.IsNullOrEmpty(device.Name) ? null : device.Name);

    internal static CoreState MapState(LibState state) => state switch
    {
        LibState.Online => CoreState.Ready,
        LibState.Unauthorized => CoreState.Unauthorized,
        LibState.Authorizing => CoreState.Authorizing,
        LibState.Recovery => CoreState.Recovery,
        LibState.Sideload => CoreState.Sideload,
        LibState.BootLoader => CoreState.Fastboot,
        _ => CoreState.Offline,
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (_monitor is not null)
        {
            _monitor.DeviceNotified -= OnNotified;
            _monitor.Dispose();
        }
    }
}
