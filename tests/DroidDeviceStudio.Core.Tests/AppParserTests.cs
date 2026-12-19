using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.Core.Tests;

public class AppParserTests
{
    private const string Pixel7 = "google-pixel7-android17";
    private const string Flip4 = "samsung-sm-f721b-android16";

    private static string Fixture(string device, string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", device, name));

    private static IReadOnlyList<AppPackage> PixelPackages() => AppParsers.ParsePackages(Fixture(Pixel7, "dumpsys-package-packages.txt"));

    [Fact]
    public void Reads_each_package_once_and_ignores_the_hidden_factory_versions()
    {
        var packages = PixelPackages();

        Assert.Equal(
            ["com.google.android.youtube", "com.verizon.services", "com.google.android.apps.tips", "com.google.android.calculator"],
            packages.Select(p => p.PackageName));
    }

    [Fact]
    public void Updated_system_app_has_the_play_store_version_and_its_splits()
    {
        var youtube = PixelPackages().Single(p => p.PackageName == "com.google.android.youtube");

        Assert.Equal("21.47.483", youtube.VersionName);
        Assert.Equal(1561317016L, youtube.VersionCode);
        Assert.Equal(32, youtube.MinSdk);
        Assert.Equal(37, youtube.TargetSdk);
        Assert.True(youtube.IsSystem);
        Assert.True(youtube.IsUpdatedSystem);
        Assert.True(youtube.IsEnabled);
        Assert.Equal("com.android.vending", youtube.InstallerPackageName);
        Assert.Equal(["base", "config.arm64_v8a", "config.en", "config.xxhdpi"], youtube.Splits);
        Assert.Equal(new DateTime(2026, 8, 3, 14, 4, 17), youtube.FirstInstallTime);
        Assert.Equal(new DateTime(2026, 12, 1, 5, 1, 33), youtube.LastUpdateTime);
    }

    [Fact]
    public void Disabled_states_are_read_per_user()
    {
        var packages = PixelPackages().ToDictionary(p => p.PackageName);

        Assert.Equal(AppEnabledState.Disabled, packages["com.verizon.services"].EnabledState);
        Assert.Equal(AppEnabledState.DisabledUser, packages["com.google.android.apps.tips"].EnabledState);
        Assert.Equal(AppEnabledState.Default, packages["com.google.android.calculator"].EnabledState);
        Assert.False(packages["com.google.android.apps.tips"].IsEnabled);
        Assert.True(packages["com.google.android.calculator"].IsEnabled);
    }

    [Fact]
    public void Version_names_with_spaces_and_null_installers_are_handled()
    {
        var packages = PixelPackages().ToDictionary(p => p.PackageName);

        Assert.Equal("9.3 (967717812)", packages["com.google.android.calculator"].VersionName);
        Assert.Null(packages["com.verizon.services"].InstallerPackageName);
        Assert.False(packages["com.verizon.services"].IsUpdatedSystem);
    }

    [Fact]
    public void Packages_of_other_users_or_removed_for_this_user_are_left_out()
    {
        const string output = """
            Packages:
              Package [com.example.work] (1):
                versionName=1.0
                pkgFlags=[ HAS_CODE ]
                User 0: ceDataInode=0 installed=false hidden=false enabled=0
                User 10: ceDataInode=1 installed=true hidden=false enabled=0
                  firstInstallTime=2026-01-02 03:04:05
              Package [com.example.mine] (2):
                versionName=2.0
                pkgFlags=[ HAS_CODE ALLOW_BACKUP ]
                User 0: ceDataInode=2 installed=true hidden=false enabled=0
                  firstInstallTime=2026-01-02 03:04:05
            """;

        var user0 = AppParsers.ParsePackages(output);
        var mine = Assert.Single(user0);
        Assert.Equal("com.example.mine", mine.PackageName);
        Assert.False(mine.IsSystem);

        var user10 = Assert.Single(AppParsers.ParsePackages(output, userId: 10));
        Assert.Equal("com.example.work", user10.PackageName);
    }

    [Fact]
    public void System_apps_removed_for_this_user_come_back_when_asked()
    {
        const string output = """
            Packages:
              Package [com.example.bloat] (1):
                versionName=1.0
                pkgFlags=[ SYSTEM HAS_CODE ]
                User 0: ceDataInode=0 installed=false hidden=false enabled=0
              Package [com.example.work] (2):
                versionName=1.0
                pkgFlags=[ HAS_CODE ]
                User 0: ceDataInode=0 installed=false hidden=false enabled=0
              Package [com.example.mine] (3):
                versionName=2.0
                pkgFlags=[ HAS_CODE ]
                User 0: ceDataInode=2 installed=true hidden=false enabled=0
            """;

        Assert.Equal(["com.example.mine"], AppParsers.ParsePackages(output).Select(p => p.PackageName));

        var all = AppParsers.ParsePackages(output, includeRemoved: true).ToDictionary(p => p.PackageName);
        Assert.Equal(2, all.Count);
        Assert.True(all["com.example.bloat"].IsRemoved);
        Assert.False(all["com.example.bloat"].IsEnabled);
        Assert.False(all["com.example.mine"].IsRemoved);
    }

    [Fact]
    public void Samsung_user_apps_and_sleeping_apps()
    {
        var output = Fixture(Flip4, "dumpsys-package-packages.txt");
        var packages = AppParsers.ParsePackages(output).ToDictionary(p => p.PackageName);

        Assert.Equal(4, packages.Count);

        // Installed from the Play Store, put to sleep by Samsung's auto_disabler.
        var translate = packages["com.google.android.apps.translate"];
        Assert.False(translate.IsSystem);
        Assert.Equal("9.21.36.816661266.2-release", translate.VersionName);
        Assert.Equal(AppEnabledState.DisabledUntilUsed, translate.EnabledState);
        Assert.True(translate.IsDormant);
        Assert.False(translate.IsEnabled);

        // Samsung's own apps from the Galaxy Store are normal user apps.
        Assert.False(packages["com.sec.android.app.popupcalculator"].IsSystem);

        Assert.Equal(AppEnabledState.Disabled, packages["com.samsung.android.knox.zt.framework"].EnabledState);
        Assert.True(packages["com.samsung.android.calendar"].IsUpdatedSystem);

        // pm -d lists sleeping apps too; they stay asleep, not disabled.
        var marked = AppParsers.WithDisabled([translate], new HashSet<string> { translate.PackageName });
        Assert.True(Assert.Single(marked).IsDormant);

        var sizes = AppParsers.ParseAppSizes(Fixture(Flip4, "dumpsys-diskstats-apps.txt"));
        Assert.Equal(new AppSize(84133376, 4788224, 212992), sizes[translate.PackageName]);
    }

    [Fact]
    public void Static_libraries_are_not_apps()
    {
        const string output = """
            Packages:
              Package [com.google.android.trichromelibrary_782700532] (1):
                versionCode=782700532 minSdk=29 targetSdk=36
                pkgFlags=[ SYSTEM ALLOW_CLEAR_USER_DATA UPDATED_SYSTEM_APP ]
                static library:
                  name:com.google.android.trichromelibrary version:782700532
                User 0: ceDataInode=1 installed=true hidden=false enabled=0
            """;

        Assert.Empty(AppParsers.ParsePackages(output));
    }

    [Fact]
    public void Manifest_disabled_apps_are_marked_from_the_pm_list()
    {
        var disabled = AppParsers.ParsePackageList("package:com.google.android.calculator\r\npackage:com.google.android.apps.tips\r\n\r\n");
        Assert.Equal(2, disabled.Count);

        var packages = AppParsers.WithDisabled(PixelPackages(), disabled).ToDictionary(p => p.PackageName);

        Assert.Equal(AppEnabledState.Disabled, packages["com.google.android.calculator"].EnabledState);
        // Already disabled by the user: keep the more specific state.
        Assert.Equal(AppEnabledState.DisabledUser, packages["com.google.android.apps.tips"].EnabledState);
        Assert.True(packages["com.google.android.youtube"].IsEnabled);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Can't find service: package")]
    [InlineData("Packages:\n  Package [broken\n    versionName=1")]
    public void Garbage_gives_an_empty_list(string output)
    {
        Assert.Empty(AppParsers.ParsePackages(output));
    }

    [Fact]
    public void Sizes_are_matched_by_position()
    {
        var sizes = AppParsers.ParseAppSizes(Fixture(Pixel7, "dumpsys-diskstats-apps.txt"));

        Assert.Equal(4, sizes.Count);
        Assert.Equal(new AppSize(49305088, 10277551, 7692288), sizes["com.google.android.apps.tips"]);

        var tips = AppParsers.WithSizes(PixelPackages(), sizes).Single(p => p.PackageName == "com.google.android.apps.tips");
        Assert.Equal(49305088, tips.AppBytes);
        Assert.Equal(10277551, tips.DataBytes);
        Assert.Equal(7692288, tips.CacheBytes);
    }

    [Theory]
    [InlineData("Package Names: [\"a\",\"b\"]\nApp Sizes: [1]\nApp Data Sizes: [1,2]\nCache Sizes: [1,2]")]
    [InlineData("Package Names: [\"a\"]\nApp Sizes: [x]\nApp Data Sizes: [1]\nCache Sizes: [1]")]
    [InlineData("Data-Free: 1K / 2K total = 50% free")]
    public void Inconsistent_size_arrays_give_no_sizes(string output)
    {
        Assert.Empty(AppParsers.ParseAppSizes(output));
    }

    [Theory]
    [InlineData("Success\r\n")]
    [InlineData("Package com.example new state: disabled-user\n")]
    [InlineData("Package com.example new state: enabled\n")]
    [InlineData("Package com.example installed for user: 0\n")]
    public void Pm_success_outputs(string output)
    {
        Assert.True(AppParsers.ParsePmResult(output).Succeeded);
    }

    [Fact]
    public void Pm_failure_with_code_and_text()
    {
        var result = AppParsers.ParsePmResult("Failure [DELETE_FAILED_DEVICE_POLICY_MANAGER: blocked by admin]\n");

        Assert.False(result.Succeeded);
        Assert.Equal("DELETE_FAILED_DEVICE_POLICY_MANAGER", result.FailureCode);
        Assert.Equal("blocked by admin", result.Message);
    }

    [Fact]
    public void Pm_failure_with_code_only()
    {
        var result = AppParsers.ParsePmResult("Failure [DELETE_FAILED_INTERNAL_ERROR]");

        Assert.Equal("DELETE_FAILED_INTERNAL_ERROR", result.FailureCode);
        Assert.Null(result.Message);
    }

    [Fact]
    public void Pm_java_exception_gives_its_message()
    {
        // Real output from the Z Flip4 (Android 16) for an unknown package, trimmed.
        const string output = """

            Exception occurred while executing 'disable-user':
            java.lang.IllegalArgumentException: Unknown package: com.nonexistent.x
            	at com.android.server.pm.PackageManagerService.-$$Nest$msetEnabledSettings(qb/113386213:949)
            	at android.os.Binder.shellCommand(Binder.java:1187)
            """;

        var result = AppParsers.ParsePmResult(output);

        Assert.False(result.Succeeded);
        Assert.Null(result.FailureCode);
        Assert.Equal("Unknown package: com.nonexistent.x", result.Message);
    }

    [Fact]
    public void Pm_unknown_output_is_a_failure()
    {
        Assert.False(AppParsers.ParsePmResult("").Succeeded);
        Assert.Equal("cmd: Can't find service: package", AppParsers.ParsePmResult("cmd: Can't find service: package\n").Message);
    }

    [Fact]
    public void Pm_success_with_details_counts_as_success()
    {
        Assert.True(AppParsers.ParsePmResult("Success: streamed 4 bytes\n").Succeeded);
    }

    [Fact]
    public void Pm_path_lists_base_and_splits()
    {
        const string output = "package:/data/app/~~a==/com.x-b==/base.apk\npackage:/data/app/~~a==/com.x-b==/split_config.arm64_v8a.apk\n\n";

        Assert.Equal(["/data/app/~~a==/com.x-b==/base.apk", "/data/app/~~a==/com.x-b==/split_config.arm64_v8a.apk"], AppParsers.ParsePmPath(output));
        Assert.Empty(AppParsers.ParsePmPath(""));
    }
}
