using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class DeviceDumpTests
{
    // Shapes from a Pixel 7 (Android 17); values made up.
    private const string Output = """
        @@dds:Properties
        [ro.build.version.release]: [17]
        [ro.serialno]: [2A271FDH000XYZ]
        [ro.boot.serialconsole]: [0]
        [persist.sys.motd]: [first line
        second line]
        [ro.empty]: []
        @@dds:SystemSettings
        screen_brightness=102
        @@dds:SecureSettings
        android_id=0123456789abcdef
        bluetooth_address=AA:BB:CC:DD:EE:FF
        search_engine={
          "name": "Google",
          "keyword": "google.com"
        }
        bluetooth_on=1
        @@dds:GlobalSettings
        device_name=Christophs Pixel
        adb_enabled=1
        @@dds:Features
        feature:android.hardware.camera
        feature:reqGlEsVersion=0x30002
        @@dds:Libraries
        library:android.ext.shared
        @@dds:Cpu
        processor	: 0
        BogoMIPS	: 49.15

        processor	: 1
        BogoMIPS	: 49.15

        Hardware	: Tensor G2
        @@dds:Memory
        MemTotal:        7736192 kB
        @@dds:Kernel
        Linux localhost 6.1.99-android14 #1 SMP PREEMPT aarch64 Toybox
        @@dds:Display
        Physical size: 1080x2400
        Physical density: 420
        """;

    private static IReadOnlyList<DumpEntry> Entries => DeviceDumpParsers.Parse(Output.Replace("\n", "\r\n", StringComparison.Ordinal));

    private static DumpEntry Get(string key) => Entries.Single(e => e.Key == key);

    [Fact]
    public void Properties_including_multi_line_and_empty_values()
    {
        Assert.Equal("17", Get("ro.build.version.release").Value);
        Assert.Equal("first line\nsecond line", Get("persist.sys.motd").Value);
        Assert.Equal("", Get("ro.empty").Value);
        Assert.Equal(5, Entries.Count(e => e.Section == DumpSection.Properties));
    }

    [Fact]
    public void Settings_keep_multi_line_values()
    {
        Assert.Equal(DumpSection.SecureSettings, Get("search_engine").Section);
        Assert.StartsWith("{\n  \"name\": \"Google\"", Get("search_engine").Value, StringComparison.Ordinal);
        Assert.EndsWith("}", Get("search_engine").Value, StringComparison.Ordinal);
        Assert.Equal("1", Get("bluetooth_on").Value);
    }

    [Fact]
    public void Features_libraries_cpu_memory_kernel_display()
    {
        Assert.Equal("", Get("android.hardware.camera").Value);
        Assert.Equal("0x30002", Get("reqGlEsVersion").Value);
        Assert.Equal(DumpSection.Libraries, Get("android.ext.shared").Section);
        Assert.Equal("49.15", Get("CPU 1 · BogoMIPS").Value);
        Assert.Equal("Tensor G2", Get("Hardware").Value);
        Assert.Equal("7736192 kB", Get("MemTotal").Value);
        Assert.StartsWith("Linux localhost", Get("uname -a").Value, StringComparison.Ordinal);
        Assert.Equal("1080x2400", Get("Physical size").Value);
    }

    [Fact]
    public void Personal_values_are_marked()
    {
        string[] personal = ["ro.serialno", "android_id", "bluetooth_address", "device_name"];
        Assert.All(personal, k => Assert.True(Get(k).IsPersonal, k));
        Assert.Equal(personal.Order(StringComparer.Ordinal), Entries.Where(e => e.IsPersonal).Select(e => e.Key).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("ril.serialnumber", "R5CW000000", true)]
    [InlineData("ro.boot.ap_serial", "0x1234ABCD", true)]
    [InlineData("persist.radio.imei", "350000000000000", true)]
    [InlineData("ro.boot.wifimacaddr", "aa:bb:cc:dd:ee:ff", true)]
    [InlineData("some.key", "owner@example.com", true)]
    [InlineData("some.other", "350000000000000", true)]
    [InlineData("some.list", "1,350000000000000,2", false)]
    [InlineData("ro.boot.serialconsole", "0", false)]
    [InlineData("lockscreen_imei_setting", "1", false)]
    [InlineData("serial_blacklist", "", false)]
    [InlineData("ro.build.date.utc", "1796303136", false)]
    public void Personal_rules(string key, string value, bool personal) => Assert.Equal(personal, DeviceDumpParsers.IsPersonal(key, value));

    [Fact]
    public void Export_hides_personal_values_and_indents_continuations()
    {
        var text = DeviceDumpParsers.Export(Entries, ["Pixel 7"], s => s.ToString(), hidePersonal: true);

        Assert.StartsWith("Pixel 7\n\n== Properties ==\nro.build.version.release = 17\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2A271FDH000XYZ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Christophs", text, StringComparison.Ordinal);
        Assert.Contains("ro.serialno = " + DeviceDumpParsers.Hidden, text, StringComparison.Ordinal);
        Assert.Contains("persist.sys.motd = first line\n    second line\n", text, StringComparison.Ordinal);
        Assert.Contains("\nandroid.hardware.camera\n", text, StringComparison.Ordinal);
        Assert.Contains("2A271FDH000XYZ", DeviceDumpParsers.Export(Entries, [], s => s.ToString(), hidePersonal: false), StringComparison.Ordinal);
    }

    [Fact]
    public void Html_export_is_encoded_and_hides_personal_values()
    {
        var html = DeviceDumpParsers.ExportHtml(Entries, "Device details – <Pixel>", ["Pixel 7"], s => s.ToString(), hidePersonal: true, "de");

        Assert.StartsWith("<!doctype html><html lang=\"de\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Device details – &lt;Pixel&gt;</title>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("2A271FDH000XYZ", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<td>ro.build.version.release</td><td>17</td>", html, StringComparison.Ordinal);
        Assert.Contains("&quot;name&quot;: &quot;Google&quot;", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"#Properties\">Properties <span>5</span></a>", html, StringComparison.Ordinal);
    }
}
