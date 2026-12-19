using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class BatteryReportTests
{
    // Shape of `dumpsys batterystats --charged` filtered by UsageCommand on a Pixel 7 (Android 17); numbers changed.
    private const string Usage = """
          Estimated battery capacity: 3962 mAh
          Last learned battery capacity: 3950 mAh
          Time on battery: 4d 21h 44m 31s 977ms (97.3%) realtime, 1h 9m 49s 358ms (1.0%) uptime
          Discharge: 2856 mAh
          Screen on: 3m 38s 485ms (0.1%) 16x, Interactive: 3m 31s 109ms (0.0%)
          Estimated power use (mAh):
            Capacity: 3962, Computed drain: 2661, actual drain: 2661
            Global
            screen: 9.23 apps: 9.23
            cpu: 75.3 apps: 85.8 duration: 4h 29m 14s 178ms
            bluetooth: 7.38 apps: 0.170
            mobile_radio: 1604 apps: 0
            wifi: 93.7 apps: 2.87
              (on battery, screen on)
              mobile_radio: 12.0 apps: 0
          UID 1000: 33.2 fg: 0.00303
          UID u0a276: 17.9 fg: 0.00443
          UID 0: 15.5 bg: 15.5
          UID u10a5: 4.0 fg: 1.0
          UID u0a99: 0.01 fg: 0.01
          UID u0a276: 2.1 bg: 2.1
          All kernel wake locks:
        """;

    [Fact]
    public void Usage_since_last_charge()
    {
        var usage = BatteryReportParsers.ParseUsage(Usage);

        Assert.Equal(new TimeSpan(4, 21, 44, 31, 977), usage.OnBattery);
        Assert.Equal(new TimeSpan(0, 0, 3, 38, 485), usage.ScreenOn);
        Assert.Equal((2856, 3962, 3950), (usage.DischargeMah, usage.EstimatedCapacityMah, usage.LearnedCapacityMah));

        // Parts: only what apps didn't use, only the totals (not the "screen on" block), tiny values dropped.
        Assert.Equal(["mobile_radio", "wifi", "bluetooth"], usage.Components.Select(c => c.Key));
        Assert.Equal(1604, usage.Components[0].Milliamphours, 1);
        Assert.Equal(90.83, usage.Components[1].Milliamphours, 2);

        // Apps: summed per uid, other users and near-zero left out, largest first.
        Assert.Equal([1000, 10276, 0], usage.Apps.Select(a => a.Uid));
        Assert.Equal(20.0, usage.Apps[1].Milliamphours, 1);
        Assert.All(usage.Apps, a => Assert.True(a.IsApp));
    }

    [Fact]
    public void Usage_without_statistics_is_empty()
    {
        var usage = BatteryReportParsers.ParseUsage("Permission Denial: can't dump BatteryStats");

        Assert.Null(usage.OnBattery);
        Assert.Empty(usage.Apps);
    }

    [Theory]
    [InlineData("u0a276", 10276)]
    [InlineData("1000", 1000)]
    [InlineData("0", 0)]
    [InlineData("u10a5", null)]
    [InlineData("1010276", null)]
    public void Uids(string text, int? uid) => Assert.Equal(uid, BatteryReportParsers.ParseUid(text));

    [Fact]
    public void Kernel_values()
    {
        const string output = "charge_full=3962000\ncharge_full_design=4326000\ncurrent_now=-480937\ncycle_count=448\n";

        Assert.Equal(new BatterySysfs(3962, 4326, 480, 448), BatteryReportParsers.ParseSysfs(output));
        Assert.Equal(new BatterySysfs(null, null, null, null), BatteryReportParsers.ParseSysfs("charge_full=\ncurrent_now=0\ncycle_count=0"));
    }

    [Theory]
    [InlineData(480937, 480)] // µA (Pixel)
    [InlineData(-1250000, 1250)]
    [InlineData(450, 450)] // mA (some Samsung kernels)
    [InlineData(-312, 312)]
    [InlineData(0, null)]
    public void Current_in_milliamps(long raw, int? ma) => Assert.Equal(ma, BatteryReportParsers.Milliamps(raw));

    [Fact]
    public void Charger_watts()
    {
        Assert.Equal(2.5, BatteryReportParsers.ChargerWatts("  Max charging current: 500000\n  Max charging voltage: 5000000\n"));
        Assert.Null(BatteryReportParsers.ChargerWatts("  Max charging current: 0\n  Max charging voltage: 0\n"));
        Assert.Null(BatteryReportParsers.ChargerWatts("  AC powered: false\n"));
    }

    [Fact]
    public void Package_uids()
    {
        var map = BatteryReportParsers.ParsePackageUids("package:com.b uid:10163\npackage:com.a uid:10163\npackage:com.c uid:10029\n");

        Assert.Equal(["com.a", "com.b"], map[10163]);
        Assert.Equal(["com.c"], map[10029]);
    }

    [Theory]
    [InlineData(BatteryHealth.Good, 92, BatteryVerdict.Good)]
    [InlineData(BatteryHealth.Good, 80, BatteryVerdict.Good)]
    [InlineData(BatteryHealth.Good, 79, BatteryVerdict.Worn)]
    [InlineData(BatteryHealth.Good, 69, BatteryVerdict.Replace)]
    [InlineData(BatteryHealth.Good, null, BatteryVerdict.Unknown)]
    [InlineData(BatteryHealth.Dead, 95, BatteryVerdict.Replace)]
    [InlineData(BatteryHealth.Failure, null, BatteryVerdict.Replace)]
    public void Verdicts(BatteryHealth health, int? percent, BatteryVerdict verdict) => Assert.Equal(verdict, BatteryReportParsers.Verdict(health, percent));

    [Fact]
    public void Live_watts() => Assert.Equal(1.96, new BatteryLive(new BatteryInfo { VoltageMillivolts = 4073 }, 480, null).Watts!.Value, 2);
}
