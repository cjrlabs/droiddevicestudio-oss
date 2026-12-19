using System.Globalization;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>Overall verdict for people who don't want to read numbers.</summary>
public enum BatteryVerdict
{
    Unknown,

    /// <summary>80 % or more of the original capacity, no fault reported.</summary>
    Good,

    /// <summary>70–79 %: noticeably shorter runtime.</summary>
    Worn,

    /// <summary>Below 70 %, or Android reports the battery as dead or failed.</summary>
    Replace,
}

/// <summary>Kernel values (<c>/sys/class/power_supply/battery</c>); Samsung locks most of them.</summary>
public sealed record BatterySysfs(int? FullMah, int? DesignMah, int? CurrentMilliamps, int? CycleCount);

/// <summary>Live values for the "now" card.</summary>
/// <param name="CurrentMilliamps">Absolute value; the direction follows from <see cref="BatteryInfo.Status"/>.</param>
/// <param name="ChargerWatts">What the charger offers (max current × max voltage), not what flows.</param>
public sealed record BatteryLive(BatteryInfo Battery, int? CurrentMilliamps, double? ChargerWatts)
{
    /// <summary>Power flowing in or out right now (voltage × current).</summary>
    public double? Watts => CurrentMilliamps is { } ma && Battery.VoltageMillivolts is { } mv ? ma * mv / 1_000_000.0 : null;
}

/// <summary>One line of "what used the battery": an app (by uid) or a part of the phone (screen, mobile network …).</summary>
public sealed record BatteryConsumer(string Key, bool IsApp, int? Uid, double Milliamphours);

/// <summary>Android's battery statistics since the last full charge (<c>dumpsys batterystats --charged</c>).</summary>
public sealed record BatteryUsage(
    TimeSpan? OnBattery, TimeSpan? ScreenOn, int? DischargeMah, int? EstimatedCapacityMah, int? LearnedCapacityMah,
    IReadOnlyList<BatteryConsumer> Components, IReadOnlyList<BatteryConsumer> Apps);

public static partial class BatteryReportParsers
{
    public const string SysfsCommand =
        "cd /sys/class/power_supply/battery && for f in charge_full charge_full_design current_now cycle_count; do echo \"$f=$(cat $f 2>/dev/null)\"; done";

    /// <summary>
    /// Only the parts of batterystats the report needs (the full dump is megabytes): the summary lines and the
    /// "Estimated power use" block with the per-uid lines.
    /// </summary>
    public const string UsageCommand =
        "dumpsys batterystats --charged | sed -E -n -e '/^  (Estimated battery capacity|Last learned battery capacity|Time on battery|Screen on|Discharge):/p' -e '/^  Estimated power use \\(mAh\\):/,/^  [^ U]/p'";

    /// <summary>Package → uid, to name the apps in the usage list.</summary>
    public const string PackageUidsCommand = "pm list packages -U";

    /// <summary>Uids of system parts: named by the app, not by a package.</summary>
    public const int RootUid = 0;
    public const int SystemUid = 1000;
    public const int FirstAppUid = 10000;

    public static BatterySysfs ParseSysfs(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && long.TryParse(line.AsSpan(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                values[line[..eq]] = value;
            }
        }

        int? Mah(string key) => values.TryGetValue(key, out var uah) && uah > 0 ? (int)(uah / 1000) : null;
        return new BatterySysfs(
            Mah("charge_full"),
            Mah("charge_full_design"),
            values.TryGetValue("current_now", out var current) ? Milliamps(current) : null,
            values.TryGetValue("cycle_count", out var cycles) && cycles > 0 ? (int)cycles : null);
    }

    /// <summary>
    /// current_now is µA on most kernels (Pixel) but mA on others (several Samsung models); the sign differs too.
    /// A phone never draws 20 A, so anything below 20 000 is taken as mA. Returns the absolute value.
    /// </summary>
    public static int? Milliamps(long raw)
    {
        var value = Math.Abs(raw);
        return value == 0 ? null : value < 20_000 ? (int)value : (int)(value / 1000);
    }

    /// <summary>"Max charging current: 500000" (µA) × "Max charging voltage: 5000000" (µV) from dumpsys battery.</summary>
    public static double? ChargerWatts(string dumpsysBattery)
    {
        ArgumentNullException.ThrowIfNull(dumpsysBattery);
        var current = MaxCurrent().Match(dumpsysBattery);
        var voltage = MaxVoltage().Match(dumpsysBattery);
        if (!current.Success || !voltage.Success)
        {
            return null;
        }

        var watts = long.Parse(current.Groups[1].Value, CultureInfo.InvariantCulture) / 1e6 * (long.Parse(voltage.Groups[1].Value, CultureInfo.InvariantCulture) / 1e6);
        return watts > 0 ? Math.Round(watts, 1) : null;
    }

    /// <summary>Samsung's dumpsys battery has "current now: 6" (mA) where the kernel file is locked.</summary>
    public static int? DumpsysCurrent(string dumpsysBattery)
    {
        ArgumentNullException.ThrowIfNull(dumpsysBattery);
        var match = CurrentNow().Match(dumpsysBattery);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw) ? Milliamps(raw) : null;
    }

    public static BatteryUsage ParseUsage(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        TimeSpan? onBattery = null;
        TimeSpan? screenOn = null;
        int? discharge = null;
        int? estimated = null;
        int? learned = null;
        var components = new List<BatteryConsumer>();
        var apps = new Dictionary<int, double>();
        var inGlobal = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("  Time on battery: ", StringComparison.Ordinal))
            {
                onBattery ??= Duration(line["  Time on battery: ".Length..]);
            }
            else if (line.StartsWith("  Screen on: ", StringComparison.Ordinal))
            {
                screenOn ??= Duration(line["  Screen on: ".Length..]);
            }
            else if (line.StartsWith("  Discharge: ", StringComparison.Ordinal))
            {
                discharge ??= LeadingInt(line["  Discharge: ".Length..]);
            }
            else if (line.StartsWith("  Estimated battery capacity: ", StringComparison.Ordinal))
            {
                estimated ??= LeadingInt(line["  Estimated battery capacity: ".Length..]);
            }
            else if (line.StartsWith("  Last learned battery capacity: ", StringComparison.Ordinal))
            {
                learned ??= LeadingInt(line["  Last learned battery capacity: ".Length..]);
            }
            else if (line == "    Global")
            {
                inGlobal = true;
            }
            else if (line.StartsWith("  UID ", StringComparison.Ordinal))
            {
                inGlobal = false;
                if (UidLine().Match(line) is { Success: true } m && ParseUid(m.Groups[1].Value) is { } uid
                    && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var mah))
                {
                    apps[uid] = apps.GetValueOrDefault(uid) + mah;
                }
            }
            else if (inGlobal && ComponentLine().Match(line) is { Success: true } c
                && double.TryParse(c.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var total)
                && double.TryParse(c.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var byApps))
            {
                // Only the 4-space lines (all of the time on battery); the indented blocks below split it by screen state.
                // What apps used is counted under the apps; the rest belongs to the part itself (radio standby …).
                var own = total - byApps;
                if (own > 0.05)
                {
                    components.Add(new BatteryConsumer(c.Groups[1].Value, false, null, own));
                }
            }
        }

        return new BatteryUsage(onBattery, screenOn, discharge, estimated, learned,
            [.. components.OrderByDescending(c => c.Milliamphours)],
            [.. apps.Where(a => a.Value > 0.05).OrderByDescending(a => a.Value).Select(a => new BatteryConsumer(a.Key.ToString(CultureInfo.InvariantCulture), true, a.Key, a.Value))]);
    }

    /// <summary>"package:com.example uid:10163" → uid → packages (apps sharing a uid are listed together).</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<string>> ParsePackageUids(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var map = new Dictionary<int, List<string>>();
        foreach (Match m in PackageUid().Matches(output))
        {
            var uid = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (!map.TryGetValue(uid, out var list))
            {
                map[uid] = list = [];
            }

            list.Add(m.Groups[1].Value);
        }

        return map.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)[.. e.Value.Order(StringComparer.Ordinal)]);
    }

    /// <summary>"u0a276" → 10276 (user 0 only), "1000" → 1000; other users' apps are left out.</summary>
    public static int? ParseUid(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.StartsWith("u0a", StringComparison.Ordinal))
        {
            return int.TryParse(text.AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var app) ? FirstAppUid + app : null;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) && uid < FirstAppUid ? uid : null;
    }

    /// <summary>"4d 21h 44m 31s 977ms (97.4%) realtime, …" → 4 days 21:44:31.977 (the first duration on the line).</summary>
    public static TimeSpan? Duration(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var total = TimeSpan.Zero;
        var any = false;
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (DurationPart().Match(part) is not { Success: true } m)
            {
                break;
            }

            var n = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            total += m.Groups[2].Value switch
            {
                "d" => TimeSpan.FromDays(n),
                "h" => TimeSpan.FromHours(n),
                "m" => TimeSpan.FromMinutes(n),
                "s" => TimeSpan.FromSeconds(n),
                _ => TimeSpan.FromMilliseconds(n),
            };
            any = true;
        }

        return any ? total : null;
    }

    /// <summary>
    /// The verdict from the remaining capacity (an estimate) and Android's own condition. Without a percentage only a
    /// reported fault gives a verdict.
    /// </summary>
    public static BatteryVerdict Verdict(BatteryHealth health, int? healthPercent)
    {
        if (health is BatteryHealth.Dead or BatteryHealth.Failure)
        {
            return BatteryVerdict.Replace;
        }

        return healthPercent switch
        {
            null => BatteryVerdict.Unknown,
            >= 80 => BatteryVerdict.Good,
            >= 70 => BatteryVerdict.Worn,
            _ => BatteryVerdict.Replace,
        };
    }

    /// <summary>Remaining capacity in percent: kernel values first, else the battery statistics' estimate against the design.</summary>
    public static int? HealthPercent(int? fullMah, int? designMah)
        => fullMah is > 0 && designMah is > 0 ? Math.Min(100, (int)Math.Round(100.0 * fullMah.Value / designMah.Value)) : null;

    private static int? LeadingInt(string text)
        => LeadingNumber().Match(text) is { Success: true } m && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    [GeneratedRegex(@"^\s*current now: (-?\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex CurrentNow();

    [GeneratedRegex(@"Max charging current:\s*(\d+)")]
    private static partial Regex MaxCurrent();

    [GeneratedRegex(@"Max charging voltage:\s*(\d+)")]
    private static partial Regex MaxVoltage();

    [GeneratedRegex(@"^  UID (\S+): ([0-9.]+)")]
    private static partial Regex UidLine();

    [GeneratedRegex(@"^    ([A-Za-z_]+): ([0-9.]+) apps: ([0-9.]+)")]
    private static partial Regex ComponentLine();

    [GeneratedRegex(@"package:(\S+) uid:(\d+)")]
    private static partial Regex PackageUid();

    [GeneratedRegex(@"^(\d+)(d|h|ms|m|s)$")]
    private static partial Regex DurationPart();

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumber();
}
