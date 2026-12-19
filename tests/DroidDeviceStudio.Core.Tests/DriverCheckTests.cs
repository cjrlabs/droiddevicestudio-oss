using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Core.Tests;

public class DriverCheckTests
{
    [Theory]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_01\6&ABC&0&0001", (ushort)0x04E8)]
    [InlineData(@"USB\VID_18d1&PID_4EE7\XYZ", (ushort)0x18D1)]
    [InlineData(@"USB\ROOT_HUB30\4&1", null)]
    public void Vendor_id(string id, ushort? vid) => Assert.Equal(vid, DriverCheck.VendorIdOf(id));

    [Fact]
    public void Reports_android_interfaces_without_driver()
    {
        UsbDeviceNode[] nodes =
        [
            new(@"USB\VID_04E8&PID_6860&MI_01\6&1", null, 28),
            new(@"USB\VID_04E8&PID_6860&MI_00\6&1", "SAMSUNG Mobile USB Modem", null),
            new(@"USB\VID_04E8&PID_61F5\S1", "Samsung Portable SSD T5", 43),
            new(@"USB\VID_18D1&PID_4EE7\P1", "Pixel 7", 22),
            new(@"USB\VID_2717&PID_FF48\X1", "MI 9", 10),
            new(@"USB\VID_046D&PID_C52B\L1", "Logitech Receiver", 28),
        ];

        var issues = DriverCheck.Evaluate(nodes);

        Assert.Equal(3, issues.Count);
        Assert.Equal(("Samsung", DriverProblem.MissingDriver), (issues[0].Vendor, issues[0].Problem));
        Assert.Equal("https://developer.samsung.com/android-usb-driver", issues[0].DriverPage.ToString());
        Assert.Equal(("Google", DriverProblem.Disabled), (issues[1].Vendor, issues[1].Problem));
        Assert.Equal(("Xiaomi", DriverProblem.Failed), (issues[2].Vendor, issues[2].Problem));
        Assert.Equal(DriverCheck.OemDrivers, issues[2].DriverPage);
    }

    [Fact]
    public void Reports_an_adb_interface_that_adb_cannot_see()
    {
        // Clean Windows 11 + Galaxy Z Flip4: winusb.inf binds the ADB interface ("ADB Interface", OK)
        // without registering the ADB device interface.
        UsbDeviceNode[] nodes =
        [
            new(@"USB\VID_04E8&PID_6860\R5", "USB-Verbundgerät", null),
            new(@"USB\VID_04E8&PID_6860&MI_01\6&1", "ADB Interface", null, IsAdbInterface: true, HasAdbDeviceInterface: false),
            new(@"USB\VID_04E8&PID_6860&MI_00\6&1", "Anna's Phone", null),
        ];

        var issue = Assert.Single(DriverCheck.Evaluate(nodes));

        Assert.Equal(("Samsung", (ushort)0x04E8, DriverProblem.NotUsableByAdb, 0), (issue.Vendor, issue.VendorId, issue.Problem, issue.ProblemCode));
    }

    [Fact]
    public void A_working_adb_interface_is_fine()
    {
        UsbDeviceNode[] nodes = [new(@"USB\VID_04E8&PID_6860&MI_01\6&1", "SAMSUNG Android ADB Interface", null, IsAdbInterface: true, HasAdbDeviceInterface: true)];

        Assert.Empty(DriverCheck.Evaluate(nodes));
    }

    [Fact]
    public void Adb_interfaces_of_unknown_vendors_count()
    {
        UsbDeviceNode[] nodes =
        [
            new(@"USB\VID_1234&PID_0001&MI_01\1", "ADB Interface", null, IsAdbInterface: true),
            new(@"USB\VID_1234&PID_0002\2", "Some Gadget", 28),
        ];

        var issue = Assert.Single(DriverCheck.Evaluate(nodes));

        Assert.Equal(("Android", DriverProblem.NotUsableByAdb), (issue.Vendor, issue.Problem));
        Assert.Equal(DriverCheck.OemDrivers, issue.DriverPage);
    }

    [Theory]
    [InlineData(@"USB\Class_ff&SubClass_42&Prot_01", true)]
    [InlineData(@"USB\CLASS_FF&SUBCLASS_42&PROT_03", true)]
    [InlineData(@"USB\Class_ff&SubClass_42", false)]
    [InlineData(@"USB\Class_06&SubClass_01&Prot_01", false)]
    public void Adb_compatible_ids(string id, bool expected) => Assert.Equal(expected, DriverCheck.IsAdbCompatibleId(id));
}
