using DroidDeviceStudio.Adb.Drivers;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Adb.Tests;

public sealed class ElevatedHelperTests
{
    [Fact]
    public void A_normal_start_is_not_a_helper_call()
    {
        Assert.Null(ElevatedHelper.TryRun([]));
        Assert.Null(ElevatedHelper.TryRun(["--some-other-flag"]));
    }

    [Theory]
    [InlineData(ElevatedHelper.FixAdbInterface)]
    [InlineData("--elevated-unknown", "x")]
    [InlineData(ElevatedHelper.FixAdbInterface, @"HKLM\SYSTEM")]
    [InlineData(ElevatedHelper.FixAdbInterface, @"USB\VID_04E8&PID_6860&MI_03\6&1a2b&0&0003\..\x")]
    [InlineData(ElevatedHelper.InstallSamsungDriver, "relative.exe")]
    [InlineData(ElevatedHelper.InstallSamsungDriver, @"C:\does-not-exist\driver.exe")]
    public void Rejects_arguments_without_doing_anything(params string[] args)
        => Assert.Equal(ElevatedExitCodes.BadArguments, ElevatedHelper.TryRun(args));

    [Fact]
    public void A_file_that_is_not_the_pinned_driver_is_a_mismatch()
    {
        var path = Path.Combine(Path.GetTempPath(), "dds-not-a-driver-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(path, "not the samsung driver");
        try
        {
            Assert.Equal(ElevatedExitCodes.Mismatch, SamsungUsbDriverInstaller.Check(path, SamsungDriverPackage.Current));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_03\6&1a2b3c4d&0&0003", true)]
    [InlineData(@"USB\VID_18D1&PID_4EE7\1A2B3C4D", true)]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_03", false)]
    [InlineData(@"PCI\VEN_8086&DEV_1234\3&1", false)]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_03\6&1a2b\x", false)]
    [InlineData(@"USB\VID_04E8&PID_6860&MI_03\6&1a2b"" /x", false)]
    public void Only_usb_instance_ids_are_accepted(string id, bool expected)
        => Assert.Equal(expected, DriverCheck.IsInterfaceInstanceId(id));

    [Theory]
    [InlineData(DriverProblem.NotUsableByAdb, @"USB\VID_2717&PID_FF48&MI_01\6&1a2b&0&0001", true)]
    [InlineData(DriverProblem.NotUsableByAdb, null, false)]
    [InlineData(DriverProblem.MissingDriver, @"USB\VID_2717&PID_FF48&MI_01\6&1a2b&0&0001", false)]
    public void Fixer_handles_only_adb_interfaces_without_the_guid(DriverProblem problem, string? id, bool expected)
    {
        var fixer = new AdbInterfaceFixer(new ElevatedLauncher(new CommandLog()));
        Assert.Equal(expected, fixer.CanInstall(new DriverIssue("Xiaomi", 0x2717, null, problem, 0, DriverCheck.OemDrivers, id)));
        Assert.Equal(0, fixer.DownloadSize);
    }

    [Fact]
    public void Issues_carry_the_instance_id_for_the_repair()
    {
        const string id = @"USB\VID_2717&PID_FF48&MI_01\6&1a2b&0&0001";
        var issue = Assert.Single(DriverCheck.Evaluate([new UsbDeviceNode(id, "ADB Interface", null, IsAdbInterface: true, HasAdbDeviceInterface: false)]));
        Assert.Equal(id, issue.InstanceId);
        Assert.Equal(DriverProblem.NotUsableByAdb, issue.Problem);
    }
}
