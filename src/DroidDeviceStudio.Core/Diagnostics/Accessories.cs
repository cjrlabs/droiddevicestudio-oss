using System.Globalization;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Diagnostics;

/// <summary>What the USB port is doing (from <c>dumpsys usb</c>, port status).</summary>
/// <param name="PhoneSupplies">The phone powers what is plugged in (power role "source").</param>
/// <param name="PhoneIsHost">The phone is the host (an OTG device is plugged in).</param>
/// <param name="PowerLimited">The port reports that the power transfer is limited (cable or charger).</param>
/// <param name="PowerBrick">A wall charger (power brick) was recognized: true/false, null when the phone doesn't say.</param>
public sealed record UsbPortStatus(bool Connected, bool PhoneSupplies, bool PhoneIsHost, bool? PowerLimited, bool? PowerBrick);

/// <summary>What the USB connection to the PC is used for.</summary>
public enum UsbMode
{
    Unknown,
    ChargingOnly,
    FileTransfer,
    Photos,
    Tethering,
    Midi,
}

/// <param name="FastChargingSetting">Samsung's "Fast charging" switch; null on other phones.</param>
public sealed record ChargingDetails(UsbPortStatus? Port, UsbMode Mode, bool? FastChargingSetting);

public enum BluetoothKind
{
    Other,
    Headphones,
    Speaker,
    Car,
    Watch,
    Computer,
    Phone,
    InputDevice,
}

/// <summary>A paired Bluetooth device. <paramref name="Active"/>: the current audio device.</summary>
public sealed record PairedDevice(string Name, BluetoothKind Kind, bool Active);

public sealed record AccessoryInfo(bool? BluetoothOn, IReadOnlyList<PairedDevice> Paired, bool WiredHeadset, bool UsbAudio, IReadOnlyList<string> UsbDevices);

public static partial class AccessoryParsers
{
    /// <summary>Port status and roles, the USB mode and Samsung's fast charging switch. Cheap enough to repeat.</summary>
    public const string ChargingCommand =
        "dumpsys usb | sed -n '/port_manager=/,$p' | grep -E '^ *(connected|power_role|data_role|is_power_transfer_limited|usb_power_brick_status)=' | head -10; "
        + "echo dds-functions; svc usb getFunctions 2>&1; "
        + "echo dds-fast; settings get system adaptive_fast_charging";

    /// <summary>
    /// Paired Bluetooth devices (only the bonded list and the active audio device; the rest of the dump has the
    /// device database with more personal data), connected audio device types and USB devices on the phone.
    /// </summary>
    public const string AccessoriesCommand =
        "dumpsys bluetooth_manager | sed -n -e '/^  enabled:/p' -e '/^  Bonded devices:/,/^ *$/p' -e '/mActiveDevice:/p'; "
        + "echo dds-audio; dumpsys audio | sed -n '/^  Connected devices:/,/^ *$/p' | grep -o 'type:0x[0-9a-fA-F]*'; "
        + "echo dds-usb; dumpsys usb | grep -o 'mProductName=[^,]*'";

    public static ChargingDetails ParseCharging(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var section = "port";
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var mode = UsbMode.Unknown;
        bool? fast = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line is "dds-functions" or "dds-fast")
            {
                section = line;
                continue;
            }

            switch (section)
            {
                case "port":
                    var eq = line.IndexOf('=', StringComparison.Ordinal);
                    if (eq > 0)
                    {
                        // The first value counts: role_combinations later lists every possible role.
                        values.TryAdd(line[..eq], line[(eq + 1)..]);
                    }

                    break;
                case "dds-functions" when line.Length > 0 && mode == UsbMode.Unknown:
                    mode = Mode(line);
                    break;
                case "dds-fast" when line is "0" or "1":
                    fast = line == "1";
                    break;
            }
        }

        UsbPortStatus? port = values.TryGetValue("connected", out var connected)
            ? new UsbPortStatus(
                connected == "true",
                values.GetValueOrDefault("power_role") == "source",
                values.GetValueOrDefault("data_role") == "host",
                values.TryGetValue("is_power_transfer_limited", out var limited) ? limited == "true" : null,
                values.GetValueOrDefault("usb_power_brick_status") switch
                {
                    "connected" => true,
                    "not_connected" => false,
                    _ => null,
                })
            : null;
        return new ChargingDetails(port, mode, fast);
    }

    /// <summary>"mtp", "ptp,adb", "none", Samsung's "sec_charging" …</summary>
    private static UsbMode Mode(string functions)
    {
        if (functions.Contains("Error", StringComparison.OrdinalIgnoreCase) || functions.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return UsbMode.Unknown;
        }

        var parts = functions.ToLowerInvariant().Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains("mtp") ? UsbMode.FileTransfer
            : parts.Contains("ptp") ? UsbMode.Photos
            : parts.Any(p => p is "rndis" or "ncm") ? UsbMode.Tethering
            : parts.Contains("midi") ? UsbMode.Midi
            : UsbMode.ChargingOnly;
    }

    public static AccessoryInfo ParseAccessories(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        bool? enabled = null;
        var bonded = new List<(string Address, string Name, BluetoothKind Kind)>();
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var audioTypes = new HashSet<long>();
        var usb = new List<string>();
        var section = "bt";
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim() is "dds-audio" or "dds-usb")
            {
                section = line.Trim();
                continue;
            }

            switch (section)
            {
                case "bt":
                    if (line.Trim().StartsWith("enabled:", StringComparison.Ordinal))
                    {
                        enabled = line.Contains("true", StringComparison.Ordinal);
                    }
                    else if (ActiveDevice().Match(line) is { Success: true } a)
                    {
                        active.Add(a.Groups[1].Value);
                    }
                    else if (Bonded().Match(line) is { Success: true } b)
                    {
                        var cod = b.Groups[3].Success ? int.Parse(b.Groups[3].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : (int?)null;
                        bonded.Add((b.Groups[1].Value, b.Groups[4].Value.Trim(), Kind(cod)));
                    }

                    break;
                case "dds-audio" when AudioType().Match(line) is { Success: true } t:
                    audioTypes.Add(long.Parse(t.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    break;
                case "dds-usb" when line.Trim().StartsWith("mProductName=", StringComparison.Ordinal):
                    var product = line.Trim()["mProductName=".Length..].Trim();
                    if (product.Length > 0 && product != "null" && !usb.Contains(product))
                    {
                        usb.Add(product);
                    }

                    break;
            }
        }

        var paired = bonded
            .Select(b => new PairedDevice(b.Name.Length > 0 ? b.Name : b.Address, b.Kind, active.Contains(b.Address)))
            .OrderByDescending(d => d.Active)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // AudioSystem.DEVICE_OUT_*: 0x4 wired headset, 0x8 wired headphone; 0x4000 USB device, 0x4000000 USB headset.
        return new AccessoryInfo(enabled, paired, audioTypes.Contains(0x4) || audioTypes.Contains(0x8),
            audioTypes.Contains(0x4000) || audioTypes.Contains(0x4000000), usb);
    }

    /// <summary>From the Bluetooth class of device (major class bits 8–12, minor bits 2–7).</summary>
    private static BluetoothKind Kind(int? cod)
    {
        if (cod is not { } c)
        {
            return BluetoothKind.Other;
        }

        var minor = (c >> 2) & 0x3F;
        return ((c >> 8) & 0x1F) switch
        {
            0x01 => BluetoothKind.Computer,
            0x02 => BluetoothKind.Phone,
            0x04 => minor switch
            {
                0x08 => BluetoothKind.Car,
                0x05 => BluetoothKind.Speaker,
                _ => BluetoothKind.Headphones,
            },
            0x05 => BluetoothKind.InputDevice,
            0x07 => BluetoothKind.Watch,
            _ => BluetoothKind.Other,
        };
    }

    // "XX:XX:XX:XX:92:CE [BR/EDR][ 0x240404 ] Name"; dual-mode devices show "addr => identity addr" first.
    [GeneratedRegex(@"^\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})(?:\s*=>\s*[0-9A-Fa-f:]{17})?\s*\[\s*([^\]]*?)\s*\](?:\[\s*0x([0-9A-Fa-f]+)\s*\])?\s*(.*)$")]
    private static partial Regex Bonded();

    [GeneratedRegex(@"mActiveDevice:\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})")]
    private static partial Regex ActiveDevice();

    [GeneratedRegex(@"type:0x([0-9a-fA-F]+)")]
    private static partial Regex AudioType();
}
