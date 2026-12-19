using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class CapabilityTests
{
    private static DeviceSnapshot Device(DeviceState state = DeviceState.Ready, string brand = "google", int? sdk = 37) => new()
    {
        Serial = "TEST123",
        Connection = DeviceConnection.Usb,
        State = state,
        Brand = brand,
        Manufacturer = brand,
        Sdk = sdk,
    };

    private static CapabilityStatus Evaluate(CapabilityRequirements requires, DeviceSnapshot device, bool expert = false, bool root = false, bool companion = false)
        => CapabilityEvaluator.Evaluate(new Capability("test", requires), new CapabilityContext(device, expert, root, companion));

    [Fact]
    public void Ready_device_without_extra_needs_is_available()
    {
        var status = Evaluate(new(), Device());

        Assert.True(status.IsAvailable);
        Assert.False(status.IsHidden);
    }

    [Theory]
    [InlineData(DeviceState.Unauthorized, UnavailableReason.NotAuthorized)]
    [InlineData(DeviceState.Authorizing, UnavailableReason.NotAuthorized)]
    [InlineData(DeviceState.Offline, UnavailableReason.NotResponding)]
    [InlineData(DeviceState.Recovery, UnavailableReason.NotInAndroid)]
    [InlineData(DeviceState.Sideload, UnavailableReason.NotInAndroid)]
    [InlineData(DeviceState.Fastboot, UnavailableReason.NotInAndroid)]
    [InlineData(DeviceState.Connecting, UnavailableReason.DeviceBusy)]
    [InlineData(DeviceState.Restarting, UnavailableReason.DeviceBusy)]
    [InlineData(DeviceState.Error, UnavailableReason.DeviceError)]
    public void Device_state_explains_why(DeviceState state, UnavailableReason expected)
    {
        var status = Evaluate(new(), Device(state));

        Assert.Equal(expected, status.Reason);
        Assert.False(status.IsHidden);
    }

    [Fact]
    public void Features_that_work_outside_android_ignore_the_state()
    {
        Assert.True(Evaluate(new() { ReadyDevice = false }, Device(DeviceState.Fastboot)).IsAvailable);
    }

    [Fact]
    public void Expert_features_are_hidden_without_expert_mode()
    {
        var requires = new CapabilityRequirements { ExpertMode = true };

        var off = Evaluate(requires, Device());
        Assert.Equal(UnavailableReason.ExpertModeOff, off.Reason);
        Assert.True(off.IsHidden);

        Assert.True(Evaluate(requires, Device(), expert: true).IsAvailable);
    }

    [Fact]
    public void Vendor_features_are_hidden_on_other_vendors()
    {
        var requires = new CapabilityRequirements { Vendors = [Vendor.Samsung] };

        var pixel = Evaluate(requires, Device(brand: "google"));
        Assert.Equal(UnavailableReason.OtherVendor, pixel.Reason);
        Assert.True(pixel.IsHidden);

        Assert.True(Evaluate(requires, Device(brand: "samsung")).IsAvailable);
    }

    [Fact]
    public void Hidden_reasons_win_over_the_device_state()
    {
        // Nothing to explain about a feature the user can't see anyway.
        var status = Evaluate(new() { ExpertMode = true }, Device(DeviceState.Unauthorized));

        Assert.Equal(UnavailableReason.ExpertModeOff, status.Reason);
    }

    [Fact]
    public void Old_android_names_the_required_level()
    {
        var status = Evaluate(new() { MinSdk = 21 }, Device(sdk: 19));

        Assert.Equal(UnavailableReason.AndroidTooOld, status.Reason);
        Assert.Equal(21, status.RequiredSdk);
        Assert.Equal("5.0", AndroidVersions.ForSdk(21));
    }

    [Fact]
    public void Unknown_sdk_does_not_block()
    {
        Assert.True(Evaluate(new() { MinSdk = 21 }, Device(sdk: null)).IsAvailable);
    }

    [Fact]
    public void Root_and_companion_are_checked_after_the_state()
    {
        Assert.Equal(UnavailableReason.NeedsRoot, Evaluate(new() { Root = true }, Device()).Reason);
        Assert.Equal(UnavailableReason.NotAuthorized, Evaluate(new() { Root = true }, Device(DeviceState.Unauthorized)).Reason);
        Assert.True(Evaluate(new() { Root = true }, Device(), root: true).IsAvailable);

        Assert.Equal(UnavailableReason.NeedsCompanion, Evaluate(new() { Companion = true }, Device()).Reason);
        Assert.True(Evaluate(new() { Companion = true }, Device(), companion: true).IsAvailable);
    }

    [Theory]
    [InlineData("Xiaomi", Vendor.Xiaomi)]
    [InlineData("Redmi", Vendor.Xiaomi)]
    [InlineData("POCO", Vendor.Xiaomi)]
    [InlineData("google", Vendor.Google)]
    [InlineData("samsung", Vendor.Samsung)]
    public void Vendors_are_matched_case_insensitive(string brand, Vendor vendor)
    {
        Assert.True(CapabilityEvaluator.IsVendor(Device(brand: brand), vendor));
    }

    [Fact]
    public void Catalog_ids_are_unique()
    {
        Assert.Equal(Features.All.Count, Features.All.Select(f => f.Id).Distinct().Count());
    }

    [Fact]
    public void System_app_removal_is_expert_only()
    {
        var status = CapabilityEvaluator.Evaluate(Features.SystemAppRemove, new CapabilityContext(Device(), ExpertMode: false));

        Assert.True(status.IsHidden);
    }

    [Fact]
    public void Every_known_api_level_from_21_has_a_name()
    {
        for (var sdk = 21; sdk <= 37; sdk++)
        {
            Assert.NotNull(AndroidVersions.ForSdk(sdk));
        }
    }
}
