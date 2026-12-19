using DroidDeviceStudio.Adb.Drivers;

namespace DroidDeviceStudio.Adb.Tests;

public class UsbDeviceScannerTests
{
    [Fact]
    public void Lists_present_usb_nodes()
    {
        var nodes = new UsbDeviceScanner().Scan();

        // A real PC has at least a root hub; CI runners (VMs without USB) have none, and the scan
        // must then return an empty list rather than fail.
        Assert.SkipWhen(nodes.Count == 0, "No USB devices on this machine (CI runner).");
        Assert.All(nodes, n => Assert.StartsWith(@"USB\", n.InstanceId, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(nodes, n => n.Description is not null);
    }

    /// <summary>Dev PC with the Samsung driver and a phone in USB debugging: the ADB interface is usable.</summary>
    [Fact]
    public void Finds_a_usable_adb_interface_when_a_phone_is_attached()
    {
        var adb = new UsbDeviceScanner().Scan().Where(n => n.IsAdbInterface).ToList();
        Assert.SkipWhen(adb.Count == 0, "No phone with USB debugging attached.");

        Assert.All(adb, n => Assert.True(n.HasAdbDeviceInterface, n.InstanceId));
    }
}
