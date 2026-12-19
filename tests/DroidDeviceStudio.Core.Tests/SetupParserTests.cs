using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public sealed class SetupParserTests
{
    [Fact]
    public void Galaxy_Z_Flip4_with_esim_and_pin()
    {
        var setup = SetupParsers.Parse("setup=1\nsim=ABSENT,LOADED\nlock=PIN\nkg=Completed\nowners=No owners \n");

        Assert.True(setup.SetupComplete);
        Assert.Equal(ScreenLockType.Pin, setup.ScreenLock);
        Assert.Equal([SimSlotState.Absent, SimSlotState.Ready], setup.Sims);
        Assert.Equal(DeviceManagement.None, setup.Management);
        Assert.Equal(KnoxGuardState.Free, setup.KnoxGuard);
    }

    [Fact]
    public void Fresh_phone_without_anything()
    {
        var setup = SetupParsers.Parse("setup=0\r\nsim=ABSENT\r\nlock=NONE\r\nkg=\r\nowners=no owners\r\n");

        Assert.False(setup.SetupComplete);
        Assert.Equal(ScreenLockType.None, setup.ScreenLock);
        Assert.Equal([SimSlotState.Absent], setup.Sims);
        Assert.Equal(KnoxGuardState.Unknown, setup.KnoxGuard);
    }

    [Theory]
    [InlineData("User 0: admin=com.example.mdm/.AdminReceiver,DeviceOwner", DeviceManagement.Company)]
    [InlineData("User 10: admin=com.example.mdm/.AdminReceiver,ProfileOwner", DeviceManagement.WorkProfile)]
    [InlineData("", DeviceManagement.None)]
    public void Owners(string owners, DeviceManagement management)
        => Assert.Equal(management, SetupParsers.Parse($"owners={owners}").Management);

    [Fact]
    public void Missing_values_stay_unknown()
    {
        var setup = SetupParsers.Parse("setup=null\nsim=,\nlock=\nkg=");

        Assert.Null(setup.SetupComplete);
        Assert.Equal(ScreenLockType.Unknown, setup.ScreenLock);
        Assert.Empty(setup.Sims);
        Assert.Equal(DeviceManagement.Unknown, setup.Management);
    }

    [Theory]
    [InlineData("NETWORK_LOCKED", SimSlotState.NetworkLocked)]
    [InlineData("PIN_REQUIRED", SimSlotState.PinRequired)]
    [InlineData("PUK_REQUIRED", SimSlotState.PukRequired)]
    [InlineData("PERM_DISABLED", SimSlotState.Disabled)]
    [InlineData("NOT_READY", SimSlotState.NotReady)]
    public void Sim_states(string state, SimSlotState expected)
        => Assert.Equal([expected], SetupParsers.Parse($"sim={state}").Sims);

    [Theory]
    [InlineData("Active", KnoxGuardState.Active)]
    [InlineData("Checking", KnoxGuardState.Active)]
    [InlineData("Locked", KnoxGuardState.Locked)]
    [InlineData("Prenormal", KnoxGuardState.Free)]
    public void Knox_guard(string state, KnoxGuardState expected)
        => Assert.Equal(expected, SetupParsers.Parse($"kg={state}").KnoxGuard);
}
