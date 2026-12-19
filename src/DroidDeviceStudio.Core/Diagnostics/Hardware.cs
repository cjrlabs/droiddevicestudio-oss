using System.Globalization;
using System.Text.Json;
using DroidDeviceStudio.Core.Companion;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Diagnostics;

/// <summary>Android's Temperature.TYPE_* (what a thermal sensor measures).</summary>
public enum ThermalKind
{
    Cpu = 0,
    Gpu = 1,
    Battery = 2,
    Skin = 3,
    UsbPort = 4,
    PowerAmplifier = 5,
    Other = -1,
}

public sealed record ThermalSensor(string Name, ThermalKind Kind, double Celsius);

/// <param name="Status">PowerManager.THERMAL_STATUS_*: 0 none, 1 light … 6 shutdown; null when unknown.</param>
public sealed record ThermalInfo(int? Status, IReadOnlyList<ThermalSensor> Sensors);

public enum StorageKind
{
    Unknown,
    Ufs,
    Emmc,
}

/// <summary>Wear of the flash memory, where the kernel lets the shell read it (often it doesn't).</summary>
/// <param name="UsedPercent">Upper bound of the device's estimate (0x01 = 0–10 % used … 0x0A = 90–100 %); &gt; 100 = past its rated life.</param>
/// <param name="ReserveState">Pre-EOL: 1 normal, 2 warning (80 % of the spare blocks used), 3 urgent.</param>
public sealed record StorageHealth(StorageKind Kind, int? UsedPercent, int? ReserveState);

/// <summary>Sequential throughput measured by the companion (file written and synced, read back past the cache).</summary>
/// <param name="ReadMBps">Null when the phone couldn't read past the cache (before Android 13, or no direct I/O).</param>
public sealed record StorageSpeed(double WriteMBps, double? ReadMBps, int SizeMB);

public sealed record CameraInfo(string Id, bool Front, int Width, int Height)
{
    public double Megapixels => Math.Round(Width * (double)Height / 1_000_000, 1);
}

public sealed record DisplayInfo(int Width, int Height, double MaxRefreshRate);

/// <summary>What the device says it has. Camera details and Wi-Fi standards come from the companion, if present.</summary>
public sealed record HardwareInfo(
    IReadOnlySet<string> Features, IReadOnlySet<int> SensorTypes, IReadOnlyList<DisplayInfo> Displays, int? CameraCount, bool? FiveG,
    IReadOnlyList<CameraInfo>? Cameras = null, IReadOnlyList<string>? WifiStandards = null);

public static partial class HardwareParsers
{
    /// <summary>Thermal status and the HAL's current temperatures (the cooling devices etc. after them aren't needed).</summary>
    public const string ThermalCommand = "dumpsys thermalservice | sed -n '1,/^Current cooling devices/p'";

    /// <summary>Which storage the phone uses, and the wear values where readable.</summary>
    public const string StorageCommand =
        "for d in /sys/devices/platform/*ufs* /sys/devices/platform/*/*ufs*; do [ -d \"$d\" ] && echo kind=ufs; done; "
        + "[ -e /sys/block/mmcblk0 ] && echo kind=emmc; "
        + "for f in /sys/devices/platform/*ufs*/health_descriptor/* /sys/devices/platform/*/*ufs*/health_descriptor/* /sys/block/mmcblk0/device/life_time /sys/block/mmcblk0/device/pre_eol_info; do "
        + "[ -r \"$f\" ] && v=$(cat \"$f\" 2>/dev/null) && echo \"${f##*/}=$v\"; done";

    /// <summary>Features, sensor types, displays, camera count and the preferred network mode in one call.</summary>
    public const string HardwareCommand =
        "pm list features; echo dds-sensors; dumpsys sensorservice | sed -n '/^Sensor List:/,/^$/p' | grep -o 'type: [a-z_.0-9]*([0-9]*)'; "
        + "echo dds-display; dumpsys display | grep 'DisplayDeviceInfo{' | grep 'type INTERNAL'; "
        + "echo dds-camera; dumpsys media.camera 2>/dev/null | grep -m1 'Number of camera devices'; "
        + "echo dds-network; getprop ro.telephony.default_network";

    public static ThermalInfo ParseThermal(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        int? status = ThermalStatus().Match(output) is { Success: true } s ? int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture) : null;

        // The HAL's current values; the cached block is the fallback (older Android has only that).
        var hal = output.IndexOf("Current temperatures from HAL:", StringComparison.Ordinal);
        var block = hal >= 0 ? output[hal..] : output;
        var sensors = new List<ThermalSensor>();
        foreach (Match m in Temperature().Matches(block))
        {
            var name = m.Groups[3].Value;
            if (sensors.Any(t => t.Name == name)
                || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var celsius)
                || double.IsNaN(celsius) || celsius is < -40 or > 150)
            {
                continue;
            }

            var type = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            sensors.Add(new ThermalSensor(name, Enum.IsDefined((ThermalKind)type) ? (ThermalKind)type : ThermalKind.Other, celsius));
        }

        return new ThermalInfo(status, [.. sensors.OrderBy(t => t.Kind == ThermalKind.Other ? 99 : (int)t.Kind).ThenBy(t => t.Name, StringComparer.Ordinal)]);
    }

    public static StorageHealth ParseStorage(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var kind = StorageKind.Unknown;
        int? used = null;
        int? reserve = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq];
            var value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "kind" when value == "ufs":
                    kind = StorageKind.Ufs;
                    break;
                case "kind" when value == "emmc" && kind == StorageKind.Unknown:
                    kind = StorageKind.Emmc;
                    break;
                case "life_time_estimation_a" or "life_time_estimation_b" or "life_time":
                    // eMMC "life_time" holds both (type A and B): the worse one counts.
                    foreach (var part in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (Hex(part) is { } level and >= 1 and <= 0x0B)
                        {
                            used = Math.Max(used ?? 0, level * 10);
                        }
                    }

                    break;
                case "eol_info" or "pre_eol_info":
                    if (Hex(value) is { } eol and >= 1 and <= 3)
                    {
                        reserve = Math.Max(reserve ?? 0, eol);
                    }

                    break;
            }
        }

        return new StorageHealth(kind, used, reserve);
    }

    private static int? Hex(string value)
    {
        var text = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    public static HardwareInfo ParseHardware(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var features = new HashSet<string>(StringComparer.Ordinal);
        var sensors = new HashSet<int>();
        var displays = new List<DisplayInfo>();
        int? cameras = null;
        bool? fiveG = null;
        var section = "features";
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            switch (line.Trim())
            {
                case "dds-sensors" or "dds-display" or "dds-camera" or "dds-network":
                    section = line.Trim()["dds-".Length..];
                    continue;
            }

            switch (section)
            {
                case "features" when line.StartsWith("feature:", StringComparison.Ordinal):
                    var name = line["feature:".Length..];
                    var eq = name.IndexOf('=', StringComparison.Ordinal);
                    features.Add(eq >= 0 ? name[..eq] : name);
                    break;
                case "sensors" when SensorType().Match(line) is { Success: true } m:
                    sensors.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                    break;
                case "display" when DisplaySize().Match(line) is { Success: true } size:
                    var rates = Fps().Matches(line).Select(r => double.TryParse(r.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0).ToList();
                    displays.Add(new DisplayInfo(int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture),
                        rates.Count > 0 ? Math.Round(rates.Max()) : 0));
                    break;
                case "camera" when CameraCount().Match(line) is { Success: true } c:
                    cameras = int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture);
                    break;
                case "network" when line.Trim().Length > 0:
                    // RILConstants: 23 and up include NR (5G); one value per SIM slot.
                    var modes = line.Split(',').Select(p => int.TryParse(p.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1).Where(n => n >= 0).ToList();
                    if (modes.Count > 0)
                    {
                        fiveG = modes.Any(n => n >= 23);
                    }

                    break;
            }
        }

        return new HardwareInfo(features, sensors, displays, cameras, fiveG);
    }

    /// <summary>The companion's <c>hardware</c> answer: cameras and supported Wi-Fi standards.</summary>
    public static (IReadOnlyList<CameraInfo> Cameras, IReadOnlyList<string>? Wifi) ParseCompanionHardware(string output)
    {
        var row = CompanionParsers.ReadRows(output).FirstOrDefault();
        var cameras = new List<CameraInfo>();
        IReadOnlyList<string>? wifi = null;
        if (row.ValueKind != JsonValueKind.Object)
        {
            return (cameras, wifi);
        }

        if (row.TryGetProperty("cameras", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in list.EnumerateArray())
            {
                if (c.TryGetProperty("w", out var w) && w.TryGetInt32(out var width) && c.TryGetProperty("h", out var h) && h.TryGetInt32(out var height) && width > 0 && height > 0)
                {
                    cameras.Add(new CameraInfo(c.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                        c.TryGetProperty("front", out var front) && front.ValueKind == JsonValueKind.True, width, height));
                }
            }
        }

        if (row.TryGetProperty("wifi", out var standards) && standards.ValueKind == JsonValueKind.Array)
        {
            wifi = [.. standards.EnumerateArray().Select(s => s.GetString()).OfType<string>()];
        }

        return (cameras, wifi);
    }

    /// <summary>The companion's <c>storage/speed</c> answer; null with <paramref name="noSpace"/> when there wasn't room.</summary>
    public static StorageSpeed? ParseSpeed(string output, out bool noSpace)
    {
        var row = CompanionParsers.ReadRows(output).FirstOrDefault();
        noSpace = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("error", out var error) && error.GetString() == "space";
        return row.ValueKind == JsonValueKind.Object
               && row.TryGetProperty("write", out var w) && w.TryGetDouble(out var write)
               && row.TryGetProperty("mb", out var mb) && mb.TryGetInt32(out var size)
            ? new StorageSpeed(Math.Round(write), row.TryGetProperty("read", out var r) && r.TryGetDouble(out var read) && read <= MaxRealReadMBps ? Math.Round(read) : null, size)
            : null;
    }

    /// <summary>Faster than any phone storage (UFS 4.0: about 4 200 MB/s): the read came from RAM after all.</summary>
    private const double MaxRealReadMBps = 6000;

    /// <summary>
    /// Rough class of the storage from the measured sequential read speed: a hint, not a measurement of the chip.
    /// </summary>
    public static string StorageClass(double readMBps) => readMBps switch
    {
        < 350 => "eMMC",
        < 1000 => "UFS 2.x",
        < 2600 => "UFS 3.x",
        _ => "UFS 4.x",
    };

    [GeneratedRegex(@"Thermal Status: (\d+)")]
    private static partial Regex ThermalStatus();

    [GeneratedRegex(@"Temperature\{mValue=([-0-9.NaE]+), mType=(-?\d+), mName=([^,}]+)")]
    private static partial Regex Temperature();

    [GeneratedRegex(@"type: [a-z_.0-9]*\((\d+)\)")]
    private static partial Regex SensorType();

    [GeneratedRegex(@"(\d+) x (\d+)")]
    private static partial Regex DisplaySize();

    [GeneratedRegex(@"fps=([0-9.]+)")]
    private static partial Regex Fps();

    [GeneratedRegex(@"Number of camera devices: (\d+)")]
    private static partial Regex CameraCount();
}
