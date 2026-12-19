using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class WirelessAdbTests
{
    [Fact]
    public void Qr_content_is_what_android_scans()
        => Assert.Equal("WIFI:T:ADB;S:dds-abc123;P:Secret42;;", WirelessAdbParsers.QrContent("dds-abc123", "Secret42"));

    [Fact]
    public void New_names_and_passwords_are_random_and_safe_for_the_qr_code()
    {
        var name = WirelessAdbParsers.NewServiceName();
        Assert.StartsWith("dds-", name, StringComparison.Ordinal);
        Assert.Equal(10, name.Length);
        var password = WirelessAdbParsers.NewPassword();
        Assert.Equal(12, password.Length);
        Assert.DoesNotContain(password, c => c is ';' or ':' or '\\');
        Assert.NotEqual(password, WirelessAdbParsers.NewPassword());
    }

    [Fact]
    public void Services_from_adb_mdns()
    {
        const string Output = "List of discovered mdns services\r\n"
            + "dds-abc123\t_adb-tls-pairing._tcp\t192.168.178.20:37123\r\n"
            + "adb-SERIAL-AbCdEf\t_adb-tls-connect._tcp.\t192.168.178.20:41005\r\n"
            + "adb-OTHER\t_adb._tcp\t192.168.178.30:5555\r\n"
            + "broken\t_adb-tls-connect._tcp\tno-port\r\n";

        var services = WirelessAdbParsers.ParseServices(Output);

        Assert.Equal(
            [
                new MdnsService("dds-abc123", MdnsServiceKind.Pairing, "192.168.178.20", 37123),
                new MdnsService("adb-SERIAL-AbCdEf", MdnsServiceKind.Connect, "192.168.178.20", 41005),
            ],
            services);
        Assert.Equal("192.168.178.20:41005", services[1].Address);
    }

    [Fact]
    public void No_services() => Assert.Empty(WirelessAdbParsers.ParseServices("List of discovered mdns services\n"));

    [Theory]
    [InlineData("192.168.1.5:5555", "192.168.1.5", 5555)]
    [InlineData("[fe80::1]:40000", "fe80::1", 40000)]
    public void Addresses(string address, string host, int port) => Assert.Equal((host, port), WirelessAdbParsers.SplitAddress(address));

    [Theory]
    [InlineData("192.168.1.5")]
    [InlineData("192.168.1.5:")]
    [InlineData(":5555")]
    [InlineData("192.168.1.5:99999")]
    public void Not_addresses(string address) => Assert.Null(WirelessAdbParsers.SplitAddress(address));

    [Theory]
    [InlineData("Successfully paired to 192.168.1.5:37123 [guid=adb-SERIAL-AbCdEf]", PairOutcome.Paired)]
    [InlineData("Failed: Wrong password or connection was dropped.", PairOutcome.WrongCode)]
    [InlineData("Failed: Unable to start pairing client.", PairOutcome.Unreachable)]
    [InlineData("error: protocol fault (couldn't read status message): Success", PairOutcome.Failed)]
    public void Pair_result(string output, PairOutcome outcome) => Assert.Equal(outcome, WirelessAdbParsers.ParsePair(output));

    [Theory]
    [InlineData("connected to 192.168.1.5:5555", true)]
    [InlineData("already connected to 192.168.1.5:5555\n", true)]
    [InlineData("failed to connect to '192.168.1.5:5555': Connection refused", false)]
    [InlineData("cannot connect to 192.168.1.5:5555: Ein Verbindungsversuch ist fehlgeschlagen", false)]
    public void Connect_result(string output, bool connected) => Assert.Equal(connected, WirelessAdbParsers.ParseConnect(output));

    [Fact]
    public void Wifi_address()
    {
        const string Output = """
            47: wlan0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500 qdisc mq state UP group default qlen 3000
                inet 192.168.178.20/24 brd 192.168.178.255 scope global wlan0
                   valid_lft forever preferred_lft forever
            """;
        Assert.Equal("192.168.178.20", WirelessAdbParsers.ParseWifiAddress(Output));
        Assert.Null(WirelessAdbParsers.ParseWifiAddress("Device \"wlan0\" does not exist."));
    }
}
