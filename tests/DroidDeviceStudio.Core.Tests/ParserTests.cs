using System.Globalization;
using System.Text;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class ParserTests
{
    private const string Flip4 = "samsung-sm-f721b-android16";
    private const string Pixel7 = "google-pixel7-android17";

    private static string Fixture(string device, string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", device, name));

    [Fact]
    public void Battery_reads_the_current_block_and_samsung_extras()
    {
        var battery = Parsers.ParseBattery(Fixture(Flip4, "dumpsys-battery.txt"));

        Assert.Equal(100, battery.LevelPercent);
        Assert.Equal(BatteryStatus.Full, battery.Status);
        Assert.Equal(BatteryHealth.Good, battery.Health);
        Assert.Equal(25.0, battery.TemperatureCelsius);
        Assert.Equal(4388, battery.VoltageMillivolts);
        Assert.Equal("Li-ion", battery.Technology);
        Assert.Equal("USB", battery.PowerSource);
        Assert.Equal(93, battery.HealthPercent);
        Assert.Equal(new DateOnly(2023, 12, 27), battery.FirstUseDate);
        Assert.Null(battery.CycleCount);
    }

    [Fact]
    public void Battery_on_pixel_takes_cycles_and_capacity_from_sysfs()
    {
        var parsed = Parsers.ParseBattery(Fixture(Pixel7, "dumpsys-battery.txt"));
        Assert.Null(parsed.CycleCount);
        Assert.Null(parsed.HealthPercent);

        var battery = Parsers.ApplyBatterySysfs(parsed, Fixture(Pixel7, "sysfs-battery.txt"));

        Assert.Equal(30, battery.LevelPercent);
        Assert.Equal(BatteryHealth.Good, battery.Health);
        Assert.Equal(447, battery.CycleCount);
        Assert.Equal(92, battery.HealthPercent); // 3 978 000 / 4 326 000 µAh
    }

    [Fact]
    public void Battery_sysfs_does_not_override_vendor_values()
    {
        var samsung = Parsers.ParseBattery(Fixture(Flip4, "dumpsys-battery.txt"));

        var battery = Parsers.ApplyBatterySysfs(samsung, "cycle_count=12\ncharge_full=1000\ncharge_full_design=2000\n");

        Assert.Equal(93, battery.HealthPercent);
        Assert.Equal(12, battery.CycleCount);
    }

    [Theory]
    [InlineData("")] // Samsung: files not readable, command prints nothing
    [InlineData("cycle_count=\ncharge_full=\ncharge_full_design=\n")]
    [InlineData("cycle_count=0\ncharge_full=3978000\ncharge_full_design=0\n")]
    [InlineData("cycle_count=-1\ncharge_full=99000000\ncharge_full_design=4326000\n")]
    public void Battery_sysfs_ignores_missing_or_implausible_values(string output)
    {
        var battery = Parsers.ApplyBatterySysfs(new BatteryInfo(), output);

        Assert.Null(battery.CycleCount);
        Assert.Null(battery.HealthPercent);
    }

    [Fact]
    public void Battery_sysfs_caps_new_cells_at_100_percent()
    {
        var battery = Parsers.ApplyBatterySysfs(new BatteryInfo(), "charge_full=4400000\r\ncharge_full_design=4326000\r\n");

        Assert.Equal(100, battery.HealthPercent);
    }

    [Fact]
    public void Battery_ignores_history_lines_outside_the_current_block()
    {
        const string output = "Current Battery Service state:\n  level: 41\n  scale: 100\n  status: 3\n"
            + "[BattActionChangedLogBuffer]\n  level: 99\n";

        Assert.Equal(41, Parsers.ParseBattery(output).LevelPercent);
    }

    [Fact]
    public void Battery_without_data_gives_unknowns()
    {
        var battery = Parsers.ParseBattery("Can't find service: battery");

        Assert.Null(battery.LevelPercent);
        Assert.Equal(BatteryHealth.Unknown, battery.Health);
        Assert.Null(battery.HealthPercent);
    }

    [Fact]
    public void Diskstats_gives_data_partition_and_nominal_size()
    {
        var storage = Parsers.ParseDiskstats(Fixture(Flip4, "dumpsys-diskstats.txt"));

        Assert.NotNull(storage);
        Assert.Equal(109_235_148L * 1024, storage.TotalBytes);
        Assert.Equal(83_544_604L * 1024, storage.FreeBytes);
        Assert.Equal(128, storage.NominalGigabytes);
    }

    [Fact]
    public void Meminfo_rounds_to_the_advertised_ram()
    {
        var memory = Parsers.ParseMeminfo(Fixture(Flip4, "proc-meminfo.txt"));

        Assert.NotNull(memory);
        Assert.Equal(7_442_748L * 1024, memory.TotalBytes);
        Assert.Equal(8, memory.NominalGigabytes);
    }

    [Theory]
    [InlineData(50_000_000_000, 64)]
    [InlineData(109_000_000_000, 128)]
    [InlineData(230_000_000_000, 256)]
    [InlineData(5_000_000_000_000, null)]
    public void Nominal_storage(long usable, int? expected) => Assert.Equal(expected, Parsers.NominalStorageGigabytes(usable));

    [Fact]
    public void Decodes_a_parcel_string()
    {
        Assert.Equal("490154203237518", Parsers.DecodeParcelString(Parcel("490154203237518")));
    }

    [Theory]
    [InlineData("Result: Parcel(ffffffe0 '....')")]
    [InlineData("Result: Parcel(00000000 ffffffff   '........')")]
    [InlineData("service: Service iphonesubinfo does not exist")]
    [InlineData("")]
    public void Parcel_errors_give_null(string output) => Assert.Null(Parsers.DecodeParcelString(output));

    [Theory]
    [InlineData("490154203237518", true)]
    [InlineData("490154203237519", false)]
    [InlineData("49015420323751", false)]
    [InlineData("49015420323751X", false)]
    [InlineData(null, false)]
    public void Imei_luhn_check(string? value, bool valid) => Assert.Equal(valid, Parsers.IsValidImei(value));

    [Fact]
    public void Samsung_product_code_gives_color_and_region()
    {
        var info = Samsung.Decode("SM-F721BZAGEUX", "SM-F721B", "EUX", "R5CWC000000");

        Assert.Equal("ZA", info.ColorCode);
        Assert.Equal("Graphite", info.ColorName);
        Assert.Equal("EUX", info.SalesCode);
        Assert.Equal("EU", info.SalesRegion);
        Assert.Equal(new DateOnly(2023, 12, 1), info.ManufacturedEstimate);
    }

    [Fact]
    public void Samsung_unknown_color_is_not_guessed()
    {
        var info = Samsung.Decode("SM-S911BZKDEUB", "SM-S911B", null, null);

        Assert.Equal("ZK", info.ColorCode);
        Assert.Null(info.ColorName);
        Assert.Equal("EUB", info.SalesCode);
        Assert.Null(info.SalesRegion);
    }

    [Theory]
    [InlineData("R5CT9000000", 2022, 9)]
    [InlineData("R58NA000000", 2020, 10)]
    [InlineData("R5CQ1000000", null, null)]
    [InlineData("R5CW0000000", null, null)]
    [InlineData("emulator-5554", null, null)]
    public void Samsung_serial_date(string serial, int? year, int? month)
        => Assert.Equal(year is null ? null : new DateOnly(year.Value, month!.Value, 1), Samsung.ManufacturedFromSerial(serial));

    /// <summary>Builds service-call output the way Android prints it (with the ASCII column).</summary>
    private static string Parcel(string value)
    {
        var words = new List<uint> { 0, (uint)value.Length };
        for (var i = 0; i < value.Length; i += 2)
        {
            uint low = value[i];
            uint high = i + 1 < value.Length ? value[i + 1] : 0u;
            words.Add(low | (high << 16));
        }

        var text = new StringBuilder("Result: Parcel(\n");
        for (var i = 0; i < words.Count; i += 4)
        {
            var row = words.Skip(i).Take(4).Select(w => w.ToString("x8", CultureInfo.InvariantCulture));
            text.Append(CultureInfo.InvariantCulture, $"0x{i * 4:x8}: {string.Join(' ', row)} '................'\n");
        }

        return text.Append("  )").ToString();
    }
}
