using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Adb.Management;

/// <summary>Reads all properties with one <c>getprop</c> (≈70 ms on a Z Flip4, 1500 values).</summary>
internal sealed class GetpropProbe(IAdbShell shell) : IDeviceProbe
{
    public async Task<ProbeResult> ProbeAsync(string serial, CancellationToken cancellationToken)
    {
        var result = await shell.RunAsync(serial, "getprop", cancellationToken, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        var props = Getprop.Parse(result.Output);
        if (props.Count == 0)
        {
            return new ProbeResult(null, "getprop returned no values.");
        }

        // Only when the properties leave it open: one more short request.
        var locked = LockState.MayBeLocked(props)
            && LockState.IsLocked((await shell.RunAsync(serial, LockState.Command, cancellationToken, TimeSpan.FromSeconds(15)).ConfigureAwait(false)).Output);
        return new ProbeResult(props, Locked: locked);
    }
}
