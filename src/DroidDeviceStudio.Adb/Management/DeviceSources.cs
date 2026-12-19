using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Adb.Management;

internal enum DeviceSourceKind
{
    Adb,
    Fastboot,
}

/// <summary>One device as a source lists it. Model/product come from <c>adb devices -l</c> where available.</summary>
internal readonly record struct SeenDevice(string Serial, DeviceState State, string? Model = null, string? CodeName = null);

/// <summary>The complete current list of one source. The manager diffs it against what it knows.</summary>
internal sealed record SourceUpdate(DeviceSourceKind Source, IReadOnlyList<SeenDevice> Devices);

/// <summary>Source of device lists (adb track-devices, fastboot polling, fakes in tests).</summary>
internal interface IDeviceSource : IDisposable
{
    /// <summary>May be raised on any thread. Handlers must not block or dispose the source.</summary>
    event Action<SourceUpdate>? Updated;

    void Start();
}

/// <summary>Result of reading a device's properties.</summary>
/// <param name="Locked">Restarted and not unlocked yet (see <see cref="DeviceState.Locked"/>).</param>
internal sealed record ProbeResult(IReadOnlyDictionary<string, string>? Properties, string? Error = null, bool Locked = false);

/// <summary>Reads the summary properties of one Ready device.</summary>
internal interface IDeviceProbe
{
    Task<ProbeResult> ProbeAsync(string serial, CancellationToken cancellationToken);
}
