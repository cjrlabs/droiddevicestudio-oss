using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class SecurityParserTests
{
    private const string Flip4 = "samsung-sm-f721b-android16";
    private const string Pixel7 = "google-pixel7-android17";

    private static string Fixture(string device, string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", device, name));

    private static Dictionary<string, string> Props(params (string Key, string Value)[] values)
        => values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

    [Fact]
    public void Retail_samsung_is_factory_state_with_frp()
    {
        var security = SecurityParsers.Parse(
            Getprop.Parse(Fixture(Flip4, "getprop-security.txt")),
            Fixture(Flip4, "security-extra.txt"),
            Fixture(Flip4, "dumpsys-account-filtered.txt"));

        Assert.Equal(BootloaderState.Locked, security.Bootloader);
        Assert.Equal(VerifiedBootState.Green, security.VerifiedBoot);
        Assert.Null(security.OemUnlockAllowed);
        Assert.False(security.SuFound);
        Assert.False(security.IsDebugBuild);
        Assert.Equal("Enforcing", security.SelinuxMode);
        Assert.False(security.KnoxTripped);
        Assert.True(security.Encrypted);
        Assert.Equal(3, security.GoogleAccounts);
        Assert.True(security.SamsungAccount);

        Assert.Equal(SecurityLevel.Good, security.Overall);
        Assert.Equal(SecurityLevel.Notice, security.FrpLevel);
    }

    [Fact]
    public void Stock_pixel_without_accounts_has_no_frp_and_no_knox()
    {
        var security = SecurityParsers.Parse(
            Getprop.Parse(Fixture(Pixel7, "getprop-security.txt")),
            Fixture(Pixel7, "security-extra.txt"),
            Fixture(Pixel7, "dumpsys-account-filtered.txt"));

        Assert.Equal(BootloaderState.Locked, security.Bootloader);
        Assert.Equal(VerifiedBootState.Green, security.VerifiedBoot);
        Assert.Null(security.KnoxTripped);
        Assert.Null(security.OemUnlockAllowed);
        Assert.Equal(0, security.GoogleAccounts);
        Assert.False(security.SamsungAccount);
        Assert.Equal(SecurityLevel.Good, security.FrpLevel);
        Assert.Equal(SecurityLevel.Good, security.Overall);
    }

    [Fact]
    public void Unlocked_and_rooted_device()
    {
        var security = SecurityParsers.Parse(
            Props(("ro.boot.flash.locked", "0"), ("ro.boot.verifiedbootstate", "orange"), ("sys.oem_unlock_allowed", "1"),
                ("ro.boot.warranty_bit", "1"), ("ro.build.tags", "release-keys")),
            "selinux=Permissive\nsu=/system/xbin/su\n",
            "User UserInfo{0:Owner:c13}:\n  Accounts: 0\n");

        Assert.Equal(BootloaderState.Unlocked, security.Bootloader);
        Assert.Equal(VerifiedBootState.Orange, security.VerifiedBoot);
        Assert.True(security.OemUnlockAllowed);
        Assert.True(security.LooksRooted);
        Assert.True(security.KnoxTripped);
        Assert.Equal(SecurityLevel.Warning, security.Overall);
        Assert.Equal(SecurityLevel.Warning, security.SelinuxLevel);
        Assert.Equal(SecurityLevel.Good, security.FrpLevel);
    }

    [Fact]
    public void Orange_boot_state_alone_means_unlocked()
    {
        var security = SecurityParsers.Parse(Props(("ro.boot.verifiedbootstate", "orange")), "", null);

        Assert.Equal(BootloaderState.Unlocked, security.Bootloader);
    }

    [Fact]
    public void Missing_values_stay_unknown()
    {
        var security = SecurityParsers.Parse(Props(), "selinux=\nsu=\n", null);

        Assert.Equal(BootloaderState.Unknown, security.Bootloader);
        Assert.Equal(VerifiedBootState.Unknown, security.VerifiedBoot);
        Assert.Null(security.SelinuxMode);
        Assert.Null(security.KnoxTripped);
        Assert.Null(security.GoogleAccounts);
        Assert.Equal(SecurityLevel.Unknown, security.FrpLevel);
        Assert.Equal(SecurityLevel.Good, security.Overall); // no su, no debug build: the root check is still known
    }

    [Theory]
    [InlineData("eng", "release-keys", "0")]
    [InlineData("userdebug", "release-keys", "0")]
    [InlineData("user", "test-keys", "0")]
    [InlineData("user", "release-keys", "1")]
    public void Debug_builds_are_flagged(string type, string tags, string debuggable)
    {
        var security = SecurityParsers.Parse(Props(("ro.build.type", type), ("ro.build.tags", tags), ("ro.debuggable", debuggable)), "", null);

        Assert.True(security.IsDebugBuild);
        Assert.Equal(SecurityLevel.Warning, security.RootLevel);
    }

    [Fact]
    public void Only_the_owner_counts_for_frp()
    {
        const string output = """
            User UserInfo{0:Owner:c13}:
              Accounts: 1
                Account {type=com.example}
            User UserInfo{10:Work profile:1030}:
              Accounts: 1
                Account {type=com.google}
            """;

        Assert.Equal((0, false), SecurityParsers.ParseAccounts(output));
    }
}
