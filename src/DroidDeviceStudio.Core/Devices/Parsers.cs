using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>
/// Parsers for shell outputs. Pure functions; fixtures from real devices live in tests/
/// (anonymized). Unknown or malformed input gives null values, never an exception.
/// </summary>
public static partial class Parsers
{
    /// <summary>
    /// <c>dumpsys battery</c>. Only the "Current Battery Service state" block counts: Samsung appends a
    /// history with old <c>level:</c> lines. Samsung extras (ASOC, first use date) are read anywhere.
    /// </summary>
    public static BatteryInfo ParseBattery(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inBlock = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Current Battery Service state", StringComparison.Ordinal))
            {
                inBlock = true;
                continue;
            }

            // The block's entries are indented (some only by one space); the first unindented line ends it.
            if (inBlock && line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                inBlock = false;
            }

            if (!inBlock)
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                values.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
            }
        }

        int? Int(string key) => values.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;
        bool Flag(string key) => values.TryGetValue(key, out var v) && v.Equals("true", StringComparison.OrdinalIgnoreCase);

        var level = Int("level");
        var scale = Int("scale") is > 0 and var s ? s : 100;
        var temperature = Int("temperature");
        var source = Flag("AC powered") ? "AC" : Flag("Wireless powered") ? "Wireless" : Flag("USB powered") ? "USB" : Flag("Dock powered") ? "Dock" : null;

        var asoc = SamsungAsoc().Match(output);
        var firstUse = SamsungFirstUse().Match(output);
        var cycles = Int("Charge cycles") ?? Int("cycle count");

        return new BatteryInfo
        {
            LevelPercent = level is null ? null : (int)Math.Round(level.Value * 100.0 / scale),
            Status = Int("status") switch
            {
                2 => BatteryStatus.Charging,
                3 => BatteryStatus.Discharging,
                4 => BatteryStatus.NotCharging,
                5 => BatteryStatus.Full,
                _ => BatteryStatus.Unknown,
            },
            Health = Int("health") switch
            {
                2 => BatteryHealth.Good,
                3 => BatteryHealth.Overheat,
                4 => BatteryHealth.Dead,
                5 => BatteryHealth.OverVoltage,
                6 => BatteryHealth.Failure,
                7 => BatteryHealth.Cold,
                _ => BatteryHealth.Unknown,
            },
            HealthPercent = asoc.Success && int.TryParse(asoc.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out var a) && a is > 0 and <= 120 ? Math.Min(a, 100) : null,
            TemperatureCelsius = temperature / 10.0,
            VoltageMillivolts = Int("voltage") is > 0 and var mv ? mv : null,
            Technology = values.TryGetValue("technology", out var tech) && tech.Length > 0 ? tech : null,
            PowerSource = source,
            // Samsung reports 0 when it doesn't track cycles: that's "unknown", not "new".
            CycleCount = cycles is > 0 ? cycles : null,
            FirstUseDate = firstUse.Success && DateOnly.TryParseExact(firstUse.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
        };
    }

    /// <summary>
    /// Shell command for <see cref="ApplyBatterySysfs"/>. Prints <c>name=value</c> per file, empty when unreadable
    /// (Samsung blocks these files for the shell user; Pixel allows them).
    /// </summary>
    public const string BatterySysfsCommand =
        "cd /sys/class/power_supply/battery && for f in cycle_count charge_full charge_full_design; do echo \"$f=$(cat $f 2>/dev/null)\"; done";

    /// <summary>
    /// Kernel power_supply values: cycle count and remaining capacity (<c>charge_full</c> / <c>charge_full_design</c>).
    /// Fills only what <paramref name="battery"/> doesn't already know (vendor values from dumpsys win).
    /// </summary>
    public static BatteryInfo ApplyBatterySysfs(BatteryInfo battery, string output)
    {
        ArgumentNullException.ThrowIfNull(battery);
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && long.TryParse(line.AsSpan(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                values.TryAdd(line[..eq], value);
            }
        }

        // Like Samsung's dumpsys: 0 cycles means "not tracked", not "new".
        int? cycles = values.TryGetValue("cycle_count", out var c) && c is > 0 and < 100_000 ? (int)c : null;

        int? health = null;
        if (values.TryGetValue("charge_full", out var full) && values.TryGetValue("charge_full_design", out var design) && full > 0 && design > 0)
        {
            var percent = (int)Math.Round(full * 100.0 / design);
            // Implausible ratios mean a broken gauge; slightly above 100 % is normal for new cells.
            health = percent is >= 10 and <= 120 ? Math.Min(percent, 100) : null;
        }

        return battery with
        {
            CycleCount = battery.CycleCount ?? cycles,
            HealthPercent = battery.HealthPercent ?? health,
        };
    }

    [GeneratedRegex(@"mSavedBatteryAsoc:\s*\[(\d+)\]")]
    private static partial Regex SamsungAsoc();

    [GeneratedRegex(@"battery FirstUseDate:\s*\[(\d{8})\]")]
    private static partial Regex SamsungFirstUse();

    /// <summary><c>dumpsys diskstats</c>: "Data-Free: 83544604K / 109235148K total = 76% free".</summary>
    public static StorageInfo? ParseDiskstats(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var match = DataFree().Match(output);
        if (!match.Success
            || !long.TryParse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out var freeK)
            || !long.TryParse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture, out var totalK)
            || totalK <= 0)
        {
            return null;
        }

        var total = totalK * 1024;
        return new StorageInfo(total, freeK * 1024, NominalStorageGigabytes(total));
    }

    [GeneratedRegex(@"Data-Free:\s*(\d+)K\s*/\s*(\d+)K total")]
    private static partial Regex DataFree();

    /// <summary>
    /// The advertised size: the usable /data partition is smaller than the flash chip (system, reserved
    /// space), so take the smallest standard size that is larger. 109 GB usable → 128 GB.
    /// </summary>
    public static int? NominalStorageGigabytes(long usableBytes)
    {
        int[] sizes = [8, 16, 32, 64, 128, 256, 512, 1024, 2048];
        var gigabytes = usableBytes / 1_000_000_000.0;
        foreach (var size in sizes)
        {
            if (gigabytes <= size)
            {
                return size;
            }
        }

        return null;
    }

    /// <summary><c>/proc/meminfo</c> MemTotal (kB). The kernel reserves some RAM, so round up: 7.1 GiB → 8 GB.</summary>
    public static MemoryInfo? ParseMeminfo(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var match = MemTotal().Match(output);
        if (!match.Success || !long.TryParse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out var kb) || kb <= 0)
        {
            return null;
        }

        var bytes = kb * 1024;
        int[] sizes = [1, 2, 3, 4, 6, 8, 10, 12, 16, 18, 20, 24, 32];
        var gib = bytes / (1024.0 * 1024 * 1024);
        int? nominal = null;
        foreach (var size in sizes)
        {
            if (gib <= size)
            {
                nominal = size;
                break;
            }
        }

        return new MemoryInfo(bytes, nominal);
    }

    [GeneratedRegex(@"MemTotal:\s*(\d+)\s*kB")]
    private static partial Regex MemTotal();

    /// <summary>
    /// Decodes a string from <c>service call</c> output:
    /// <c>Result: Parcel(0x00000000: 00000000 0000000f 00350033 …)</c>. Word 1 is the status, word 2 the
    /// length in UTF-16 units, then two little-endian UTF-16 units per 32-bit word.
    /// Returns null for errors, null strings (length -1) and malformed output.
    /// </summary>
    public static string? DecodeParcelString(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var words = new List<uint>();
        foreach (Match line in ParcelLine().Matches(output))
        {
            foreach (Capture word in line.Groups[1].Captures)
            {
                words.Add(uint.Parse(word.ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
        }

        if (words.Count < 2 || words[0] != 0)
        {
            return null;
        }

        var length = unchecked((int)words[1]);
        if (length <= 0 || length > (words.Count - 2) * 2)
        {
            return null;
        }

        var text = new StringBuilder(length);
        for (var i = 2; i < words.Count && text.Length < length; i++)
        {
            text.Append((char)(words[i] & 0xFFFF));
            if (text.Length < length)
            {
                text.Append((char)(words[i] >> 16));
            }
        }

        return text.ToString();
    }

    // One capture per 32-bit word; the ASCII column at the end is ignored.
    [GeneratedRegex(@"0x[0-9a-fA-F]{8}:(?:\s+([0-9a-fA-F]{8}))+")]
    private static partial Regex ParcelLine();

    /// <summary>15 digits with a valid Luhn check digit.</summary>
    public static bool IsValidImei(string? value)
    {
        if (value is not { Length: 15 } || !value.All(char.IsAsciiDigit))
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < 15; i++)
        {
            var digit = value[i] - '0';
            if (i % 2 == 1)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
        }

        return sum % 10 == 0;
    }

    /// <summary>ro.build.version.security_patch "2026-08-05".</summary>
    public static DateOnly? ParseDate(string? value)
        => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
