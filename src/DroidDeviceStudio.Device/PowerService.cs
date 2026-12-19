using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

public interface IDevicePowerService
{
    /// <summary>Which targets make sense for this device in its current state.</summary>
    IReadOnlyList<RebootTarget> AvailableTargets(DeviceSnapshot device);

    /// <summary>
    /// Sends the reboot and tells the device manager to expect the device back (not for power off).
    /// Returns false when the device didn't leave (request silently ignored).
    /// </summary>
    Task<bool> RebootAsync(DeviceSnapshot device, RebootTarget target, CancellationToken cancellationToken);
}

public sealed class DevicePowerService(IAdbHost host, IAdbShell shell, ICommandRunner runner, IDeviceManager devices) : IDevicePowerService
{
    public IReadOnlyList<RebootTarget> AvailableTargets(DeviceSnapshot device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.State switch
        {
            DeviceState.Ready => Samsung.IsSamsung(device.Brand, device.Manufacturer)
                ? [RebootTarget.System, RebootTarget.Recovery, RebootTarget.Download, RebootTarget.PowerOff]
                : [RebootTarget.System, RebootTarget.Recovery, RebootTarget.Bootloader, RebootTarget.PowerOff],
            DeviceState.Recovery or DeviceState.Sideload => [RebootTarget.System, RebootTarget.Bootloader],
            DeviceState.Fastboot => [RebootTarget.System, RebootTarget.Recovery, RebootTarget.Bootloader],
            _ => [],
        };
    }

    public async Task<bool> RebootAsync(DeviceSnapshot device, RebootTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!AvailableTargets(device).Contains(target))
        {
            throw new InvalidOperationException($"{target} is not available in state {device.State}.");
        }

        // Register before sending: the device can be gone before the command returns.
        var left = target == RebootTarget.PowerOff ? null : devices.ExpectRestartAsync(device.Serial, cancellationToken);

        if (device.State == DeviceState.Fastboot)
        {
            var args = target switch
            {
                RebootTarget.Recovery => new[] { "-s", device.Serial, "reboot", "recovery" },
                RebootTarget.Bootloader => ["-s", device.Serial, "reboot", "bootloader"],
                _ => ["-s", device.Serial, "reboot"],
            };
            var result = await runner.RunAsync(new CommandRequest(host.Tools.FastbootPath, args, device.Serial, TimeSpan.FromSeconds(20)), cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new IOException(string.IsNullOrWhiteSpace(result.ErrorOutput) ? $"fastboot exit code {result.ExitCode}" : result.ErrorOutput.Trim());
            }
        }
        else
        {
            await shell.RebootAsync(device.Serial, target, cancellationToken).ConfigureAwait(false);
        }

        return left is null || await left.ConfigureAwait(false);
    }
}
