using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.Device;

public interface IHardwareService
{
    Task<ThermalInfo> GetThermalAsync(string serial, CancellationToken cancellationToken);

    /// <summary>USB port roles, USB mode and Samsung's fast charging switch.</summary>
    Task<ChargingDetails> GetChargingAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Paired Bluetooth devices, wired/USB audio and USB devices plugged into the phone.</summary>
    Task<AccessoryInfo> GetAccessoriesAsync(string serial, CancellationToken cancellationToken);

    Task<StorageHealth> GetStorageHealthAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Features, sensors, displays; cameras and Wi-Fi standards too when the companion is available.</summary>
    Task<HardwareInfo> GetHardwareAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Runs the companion's speed test (a few seconds). Null when less than 1 GB would stay free.</summary>
    Task<StorageSpeed?> RunSpeedTestAsync(string serial, int sizeMB, CancellationToken cancellationToken);
}

public sealed class HardwareService(IAdbShell shell, ICompanionService companion) : IHardwareService
{
    private static readonly TimeSpan SpeedTimeout = TimeSpan.FromMinutes(3);

    public async Task<ThermalInfo> GetThermalAsync(string serial, CancellationToken cancellationToken)
        => HardwareParsers.ParseThermal((await shell.RunAsync(serial, HardwareParsers.ThermalCommand, cancellationToken).ConfigureAwait(false)).Output);

    public async Task<ChargingDetails> GetChargingAsync(string serial, CancellationToken cancellationToken)
        => AccessoryParsers.ParseCharging((await shell.RunAsync(serial, AccessoryParsers.ChargingCommand, cancellationToken).ConfigureAwait(false)).Output);

    public async Task<AccessoryInfo> GetAccessoriesAsync(string serial, CancellationToken cancellationToken)
        => AccessoryParsers.ParseAccessories((await shell.RunAsync(serial, AccessoryParsers.AccessoriesCommand, cancellationToken).ConfigureAwait(false)).Output);

    public async Task<StorageHealth> GetStorageHealthAsync(string serial, CancellationToken cancellationToken)
        => HardwareParsers.ParseStorage((await shell.RunAsync(serial, HardwareParsers.StorageCommand, cancellationToken).ConfigureAwait(false)).Output);

    public async Task<HardwareInfo> GetHardwareAsync(string serial, CancellationToken cancellationToken)
    {
        var info = HardwareParsers.ParseHardware((await shell.RunAsync(serial, HardwareParsers.HardwareCommand, cancellationToken).ConfigureAwait(false)).Output);
        if (!companion.IsAvailable)
        {
            return info;
        }

        try
        {
            await companion.EnsureAsync(serial, cancellationToken).ConfigureAwait(false);
            var output = await companion.QueryAsync(serial, "hardware", cancellationToken).ConfigureAwait(false);
            var (cameras, wifi) = HardwareParsers.ParseCompanionHardware(output);
            return info with { Cameras = cameras.Count > 0 ? cameras : null, WifiStandards = wifi };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return info; // the list works without the details
        }
    }

    public async Task<StorageSpeed?> RunSpeedTestAsync(string serial, int sizeMB, CancellationToken cancellationToken)
    {
        await companion.EnsureAsync(serial, cancellationToken).ConfigureAwait(false);
        var output = await companion.QueryAsync(serial, $"storage/speed?mb={sizeMB.ToString(System.Globalization.CultureInfo.InvariantCulture)}", cancellationToken, SpeedTimeout).ConfigureAwait(false);
        var speed = HardwareParsers.ParseSpeed(output, out var noSpace);
        return speed is not null || noSpace ? speed : throw new InvalidDataException("The companion gave no speed test result.");
    }
}
