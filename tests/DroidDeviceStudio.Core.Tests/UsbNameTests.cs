using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Core.Tests;

public sealed class UsbNameTests
{
    private static readonly UsbDeviceNode[] Nodes =
    [
        new(@"USB\VID_04E8&PID_6860\R5CW00000AB", "My Phone", null, ReportedName: "SAMSUNG_Android"),
        new(@"USB\VID_04E8&PID_6860&MI_03\6&1a2b&0&0003", "ADB Interface", null, IsAdbInterface: true, HasAdbDeviceInterface: true),
        new(@"USB\VID_18D1&PID_4EE7\2A27000000XYZ", "Pixel 7", null, ReportedName: "Pixel 7"),
        new(@"USB\VID_1234&PID_0001\ABC", "Stick", null, ReportedName: "Flash Disk"),
        new(@"USB\VID_18D1&PID_4EE7\9Z8Y7X6W", "Handheld", null, ReportedName: "KONA-HDK _SN:9Z8Y7X6W"),
        new(@"USB\VID_18D1&PID_4EE7\AB12CD34", "Other", null, ReportedName: "Retro Handheld AB12CD34"),
    ];

    [Theory]
    [InlineData("R5CW00000AB", "Samsung", null)]
    [InlineData("r5cw00000ab", "Samsung", null)]
    [InlineData("9Z8Y7X6W", null, null)]
    [InlineData("AB12CD34", null, "Retro Handheld")]
    [InlineData("2A27000000XYZ", "Google", "Pixel 7")]
    [InlineData("ABC", null, "Flash Disk")]
    [InlineData("6&1a2b&0&0003", null, null)]
    [InlineData("unknown", null, null)]
    public void Finds_the_phone_by_its_usb_serial(string serial, string? vendor, string? product)
        => Assert.Equal((vendor, product), DriverCheck.FindByUsbSerial(Nodes, serial));
}
