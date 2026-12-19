using System.Collections.Concurrent;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Backup;

namespace DroidDeviceStudio.Device;

/// <summary>
/// The key that finds a device's data on the PC again (backups, crash history). It comes from the hardware serial
/// number, not from the adb serial: over WLAN adb calls the same phone "192.168.…:5555" or "adb-…._adb-tls-connect._tcp".
/// On the cable both are the same, so keys of older backups stay valid.
/// </summary>
public interface IDeviceKeyResolver
{
    Task<string> GetAsync(string serial, CancellationToken cancellationToken);

    /// <summary>The device is gone: another phone can get the same WLAN address later.</summary>
    void Forget(string serial);
}

public sealed class DeviceKeyResolver(IAdbShell shell) : IDeviceKeyResolver
{
    private readonly ConcurrentDictionary<string, string> _keys = new(StringComparer.Ordinal);

    public async Task<string> GetAsync(string serial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serial);
        if (_keys.TryGetValue(serial, out var key))
        {
            return key;
        }

        var result = await shell.RunAsync(serial, "getprop ro.serialno; getprop ro.boot.serialno", cancellationToken).ConfigureAwait(false);
        var hardware = result.Output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        key = DeviceKeys.From(hardware ?? serial);
        _keys[serial] = key;
        return key;
    }

    public void Forget(string serial) => _keys.TryRemove(serial, out _);
}
