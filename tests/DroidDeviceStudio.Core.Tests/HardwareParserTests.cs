using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.Core.Tests;

public sealed class HardwareParserTests
{
    // Shapes as on the Z Flip4 (Android 16).
    private const string Thermal = """
        IsStatusOverride: false
        Thermal Status: 2
        Cached temperatures:
        	Temperature{mValue=30.0, mType=0, mName=AP, mStatus=0}
        HAL Ready: true
        Current temperatures from HAL:
        	Temperature{mValue=24.0, mType=0, mName=AP, mStatus=0}
        	Temperature{mValue=25.0, mType=2, mName=BAT, mStatus=0}
        	Temperature{mValue=25.5, mType=5, mName=PA1THM, mStatus=0}
        	Temperature{mValue=26.0, mType=3, mName=SKIN, mStatus=0}
        	Temperature{mValue=NaN, mType=1, mName=GPU, mStatus=0}
        	Temperature{mValue=21.9, mType=4, mName=USB, mStatus=0}
        Current cooling devices from HAL:
        """;

    [Fact]
    public void Thermal_takes_the_hals_current_values()
    {
        var info = HardwareParsers.ParseThermal(Thermal);

        Assert.Equal(2, info.Status);
        Assert.Equal(["AP", "BAT", "SKIN", "USB", "PA1THM"], info.Sensors.Select(s => s.Name));
        Assert.Equal(24.0, info.Sensors[0].Celsius);
        Assert.Equal(ThermalKind.PowerAmplifier, info.Sensors[^1].Kind);
    }

    [Fact]
    public void Storage_kind_and_wear()
    {
        Assert.Equal(new StorageHealth(StorageKind.Ufs, null, null), HardwareParsers.ParseStorage("kind=ufs\nkind=ufs\n"));
        Assert.Equal(new StorageHealth(StorageKind.Ufs, 20, 1),
            HardwareParsers.ParseStorage("kind=ufs\nlife_time_estimation_a=0x01\nlife_time_estimation_b=0x02\neol_info=0x01\n"));
        Assert.Equal(new StorageHealth(StorageKind.Emmc, 110, 2), HardwareParsers.ParseStorage("kind=emmc\nlife_time=0x0B 0x03\npre_eol_info=0x02\n"));
        Assert.Equal(StorageKind.Unknown, HardwareParsers.ParseStorage("").Kind);
    }

    [Fact]
    public void Hardware_from_features_sensors_displays_and_network_mode()
    {
        const string output = """
            feature:android.hardware.nfc
            feature:android.hardware.telephony.euicc
            feature:com.sec.feature.sensorhub=29
            dds-sensors
            type: android.sensor.accelerometer(1)
            type: android.sensor.hinge_angle(36)
            type: com.samsung.sensor.grip(65560)
            dds-display
              DisplayDeviceInfo{"Built-in Screen": uniqueId="local:1", 1080 x 2640, modeId 3, supportedModes [{id=1, width=1080, height=2640, fps=120.00001, vsync=120.00001}, {id=2, fps=60.000004}], 625 x 424 dpi, type INTERNAL}
              DisplayDeviceInfo{"Built-in Screen": uniqueId="local:2", 512 x 260, modeId 8, supportedModes [{id=8, fps=60.000004}], type INTERNAL}
            dds-camera
            Number of camera devices: 4
            dds-network
            26,26
            """;

        var h = HardwareParsers.ParseHardware(output);

        Assert.Contains("android.hardware.nfc", h.Features);
        Assert.Contains("com.sec.feature.sensorhub", h.Features);
        Assert.Equal([1, 36, 65560], h.SensorTypes.Order());
        Assert.Equal([new DisplayInfo(1080, 2640, 120), new DisplayInfo(512, 260, 60)], h.Displays);
        Assert.Equal(4, h.CameraCount);
        Assert.True(h.FiveG);
        Assert.False(HardwareParsers.ParseHardware("dds-network\n9\n").FiveG);
        Assert.Null(HardwareParsers.ParseHardware("dds-network\n\n").FiveG);
    }

    [Fact]
    public void Companion_answers()
    {
        var (cameras, wifi) = HardwareParsers.ParseCompanionHardware(
            """Row: 0 json={"cameras":[{"id":"0","front":false,"w":4000,"h":3000},{"id":"1","front":true,"w":3264,"h":2448}],"wifi":["11n","11ac","11ax"]}""");
        Assert.Equal(12.0, cameras[0].Megapixels);
        Assert.True(cameras[1].Front);
        Assert.Equal(["11n", "11ac", "11ax"], wifi);

        Assert.Equal(new StorageSpeed(1204, 1876, 256), HardwareParsers.ParseSpeed("""Row: 0 json={"write":1203.6,"read":1876.2,"mb":256}""", out var noSpace));
        Assert.False(noSpace);
        Assert.Null(HardwareParsers.ParseSpeed("""Row: 0 json={"error":"space"}""", out noSpace));
        Assert.True(noSpace);
        Assert.Equal("UFS 3.x", HardwareParsers.StorageClass(1876));
        Assert.Equal(new StorageSpeed(150, null, 256), HardwareParsers.ParseSpeed("""Row: 0 json={"write":150.2,"mb":256}""", out _));
        Assert.Equal(new StorageSpeed(150, null, 256), HardwareParsers.ParseSpeed("""Row: 0 json={"write":150.2,"read":25000.0,"mb":256}""", out _));
    }

    [Fact]
    public void Samsung_current_from_dumpsys()
    {
        Assert.Equal(6, BatteryReportParsers.DumpsysCurrent("  voltage: 4306\r\n  current now: 6\r\n  charge counter: 3282124\r\n"));
        Assert.Equal(1250, BatteryReportParsers.DumpsysCurrent("  current now: -1250000\n"));
        Assert.Null(BatteryReportParsers.DumpsysCurrent("  voltage: 4306\n"));
    }
}

public sealed class CompanionFallbackTests
{
    [Fact]
    public void Missing_content_command_is_recognized()
    {
        Assert.True(Companion.CompanionParsers.IsContentMissing("/system/bin/sh: content: inaccessible or not found\n"));
        Assert.True(Companion.CompanionParsers.IsContentMissing("sh: content: not found\n"));
        Assert.False(Companion.CompanionParsers.IsContentMissing("Row: 0 json={}\n"));
    }

    [Fact]
    public void Broadcast_reads_and_removes_the_answer_file()
    {
        var command = Companion.CompanionParsers.BroadcastQueryCommand("content://media/external/images/media", "_id:_data");
        Assert.Matches(@"^f=/sdcard/Android/data/com\.cjrlabs\.dds\.companion/files/out/[0-9a-f]{32}\.txt; am broadcast -f 32 -n com\.cjrlabs\.dds\.companion/\.ShellReceiver "
            + @"--es op query --es uri 'content://media/external/images/media' --es projection '_id:_data' --es id [0-9a-f]{32} >/dev/null 2>&1; cat \$f 2>/dev/null; rm -f \$f$", command);
    }

    [Fact]
    public void Trash_without_content_command_counts_as_refused()
        => Assert.Contains("not found", Media.MediaParsers.TrashCommand([new Media.MediaItem(5, Media.MediaKind.Image, "/sdcard/DCIM/a.jpg", "a.jpg", "DCIM", 1, DateTimeOffset.UnixEpoch, 1, 1, null)], true), StringComparison.Ordinal);
}

public sealed class MirrorDisplayTests
{
    [Fact]
    public void Lists_the_screens_scrcpy_reports()
    {
        const string output = """
            scrcpy 5.0.1 <https://github.com/Genymobile/scrcpy>
            [server] INFO: List of displays:
                --display-id=0    (1920x1080)
                --display-id=4    (1240x1080)
            """;
        Assert.Equal([new Mirroring.MirrorDisplay(0, 1920, 1080), new Mirroring.MirrorDisplay(4, 1240, 1080)], Mirroring.ScrcpyArguments.ParseDisplays(output));
    }

    [Fact]
    public void Main_screen_needs_no_argument_others_do()
    {
        Assert.DoesNotContain(Mirroring.ScrcpyArguments.Build("x", new Mirroring.MirrorOptions("T", DisplayId: 0)), a => a.StartsWith("--display-id", StringComparison.Ordinal));
        Assert.Contains("--display-id=4", Mirroring.ScrcpyArguments.Build("x", new Mirroring.MirrorOptions("T", DisplayId: 4)));
    }
}

public sealed class ChipTests
{
    [Theory]
    [InlineData("QTI", "SM8475", "Qualcomm Snapdragon 8+ Gen 1 (SM8475)")]
    [InlineData("Google", "GS201", "Google Tensor G2 (GS201)")]
    [InlineData("Mediatek", "MT6983", "MediaTek MT6983")]
    [InlineData(null, "SM8550", "Snapdragon 8 Gen 2 (SM8550)")]
    [InlineData("QTI", null, null)]
    [InlineData("Google", "Tensor G5", "Google Tensor G5")]
    public void Describes_the_processor(string? manufacturer, string? model, string? expected)
        => Assert.Equal(expected, Devices.Chips.Describe(manufacturer, model));
}

public sealed class LockStateTests
{
    [Fact]
    public void Before_first_unlock_is_recognized()
    {
        Assert.True(Devices.LockState.IsLocked("  Started users state: [0=RUNNING_LOCKED]\n"));
        Assert.False(Devices.LockState.IsLocked("  Started users state: [0=RUNNING_UNLOCKED]\n"));
        Assert.False(Devices.LockState.IsLocked(""));
    }

    [Fact]
    public void Only_file_encrypted_devices_without_unlocked_storage_are_asked()
    {
        Assert.True(Devices.LockState.MayBeLocked(new Dictionary<string, string> { ["ro.crypto.type"] = "file" }));
        Assert.False(Devices.LockState.MayBeLocked(new Dictionary<string, string> { ["ro.crypto.type"] = "file", ["sys.user.0.ce_available"] = "true" }));
        Assert.False(Devices.LockState.MayBeLocked(new Dictionary<string, string> { ["ro.crypto.type"] = "block" }));
        Assert.False(Devices.LockState.MayBeLocked(new Dictionary<string, string>()));
    }
}

public sealed class AppCrashReportTests
{
    [Fact]
    public void Report_leaves_out_user_name_pc_name_and_profile()
    {
        var error = new InvalidOperationException(@"Could not open C:\Users\Max Muster\AppData\Local\x.json on MAXPC");
        var report = Privacy.AppCrashReports.Build(error, "1.0.0", "Windows 11", "de-DE", DateTimeOffset.UnixEpoch,
            [@"C:\Users\Max Muster", "Max Muster", "MAXPC", null]);
        Assert.Contains("Version: 1.0.0", report, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Max", report, StringComparison.Ordinal);
        Assert.DoesNotContain("MAXPC", report, StringComparison.Ordinal);
        Assert.Contains(@"…\AppData\Local\x.json", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Mail_link_fits_and_says_when_it_was_shortened()
    {
        var shortLink = Privacy.AppCrashReports.MailtoLink("a@b.c", "Crash", "line 1\nä", "[cut]");
        Assert.Equal("mailto:a@b.c?subject=Crash&body=line%201%0A%C3%A4", shortLink);

        var body = string.Join('\n', Enumerable.Range(0, 400).Select(i => $"   at Some.Namespace.Type.Method{i}()"));
        var link = Privacy.AppCrashReports.MailtoLink("a@b.c", "Crash", body, "[cut]");
        Assert.True(link.Length <= Privacy.AppCrashReports.MaxMailtoLength);
        Assert.Contains("Method0", link, StringComparison.Ordinal);
        Assert.EndsWith(Uri.EscapeDataString("\n[cut]"), link, StringComparison.Ordinal);
    }
}
