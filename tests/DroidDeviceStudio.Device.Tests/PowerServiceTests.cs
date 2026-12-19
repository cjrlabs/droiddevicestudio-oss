using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device.Tests;

public class PowerServiceTests
{
    private static DeviceSnapshot Device(DeviceState state, string brand) => new()
    {
        Serial = "X",
        Connection = DeviceConnection.Usb,
        State = state,
        Brand = brand,
    };

    // AvailableTargets doesn't touch its dependencies.
    private static readonly DevicePowerService Power = new(null!, null!, null!, null!);

    [Fact]
    public void Samsung_gets_download_mode_instead_of_bootloader()
    {
        var targets = Power.AvailableTargets(Device(DeviceState.Ready, "samsung"));

        Assert.Contains(RebootTarget.Download, targets);
        Assert.DoesNotContain(RebootTarget.Bootloader, targets);
    }

    [Fact]
    public void Others_get_the_bootloader()
    {
        var targets = Power.AvailableTargets(Device(DeviceState.Ready, "google"));

        Assert.Contains(RebootTarget.Bootloader, targets);
        Assert.DoesNotContain(RebootTarget.Download, targets);
    }

    [Theory]
    [InlineData(DeviceState.Unauthorized)]
    [InlineData(DeviceState.Offline)]
    [InlineData(DeviceState.Restarting)]
    public void No_actions_without_a_working_connection(DeviceState state)
        => Assert.Empty(Power.AvailableTargets(Device(state, "google")));

    [Fact]
    public void Fastboot_can_always_restart_back()
        => Assert.Contains(RebootTarget.System, Power.AvailableTargets(Device(DeviceState.Fastboot, "samsung")));
}
