using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.Core.Tests;

public sealed class AccessoryParserTests
{
    // Galaxy Z Flip4 on a PC's USB port, "charging only" (anonymized).
    private const string FlipCharging = """
              connected=true
                connected=true
                power_role=sink
                data_role=device
                    power_role=source
                    data_role=host
                    power_role=sink
                    data_role=device
                is_power_transfer_limited=false
                usb_power_brick_status=unknown
        dds-functions
        sec_charging
        dds-fast
        1
        """;

    private const string FlipAccessories = """
          enabled: true
          Bonded devices:
                        00:11:22:33:D7:E3 => 00:11:22:33:DA:67 [ DUAL ][ 0x000704 ] Galaxy Watch
                        00:11:22:33:92:CE [BR/EDR][ 0x240404 ] Headphones X

          mActiveDevice: null
          mActiveDevice: 00:11:22:33:92:CE
        dds-audio
        type:0x2
        type:0x4000000
        dds-usb
        mProductName=USB Stick
        """;

    [Fact]
    public void Charging_reads_the_current_roles_not_the_combinations()
    {
        var details = AccessoryParsers.ParseCharging(FlipCharging);
        Assert.Equal(new UsbPortStatus(true, false, false, false, null), details.Port);
        Assert.Equal(UsbMode.ChargingOnly, details.Mode);
        Assert.True(details.FastChargingSetting);
    }

    [Theory]
    [InlineData("mtp,adb", UsbMode.FileTransfer)]
    [InlineData("ptp", UsbMode.Photos)]
    [InlineData("rndis", UsbMode.Tethering)]
    [InlineData("none", UsbMode.ChargingOnly)]
    [InlineData("Error: something", UsbMode.Unknown)]
    public void Usb_mode(string functions, UsbMode expected)
        => Assert.Equal(expected, AccessoryParsers.ParseCharging($"dds-functions\n{functions}\ndds-fast\nnull\n").Mode);

    [Fact]
    public void Without_port_or_setting_both_stay_unknown()
    {
        var details = AccessoryParsers.ParseCharging("dds-functions\nmtp\ndds-fast\nnull\n");
        Assert.Null(details.Port);
        Assert.Null(details.FastChargingSetting);
    }

    [Fact]
    public void Accessories_list_paired_devices_with_kind_and_active_first()
    {
        var info = AccessoryParsers.ParseAccessories(FlipAccessories);
        Assert.True(info.BluetoothOn);
        Assert.Equal(
            [new PairedDevice("Headphones X", BluetoothKind.Headphones, true), new PairedDevice("Galaxy Watch", BluetoothKind.Watch, false)],
            info.Paired);
        Assert.False(info.WiredHeadset);
        Assert.True(info.UsbAudio);
        Assert.Equal(["USB Stick"], info.UsbDevices);
    }

    [Fact]
    public void Bluetooth_off_and_nothing_connected()
    {
        var info = AccessoryParsers.ParseAccessories("  enabled: false\ndds-audio\ntype:0x2\ndds-usb\n");
        Assert.False(info.BluetoothOn);
        Assert.Empty(info.Paired);
        Assert.False(info.WiredHeadset);
        Assert.Empty(info.UsbDevices);
    }
}
