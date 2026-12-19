using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Read-only: the battery report of the first ready device. Prints only numbers (no package names).
/// Opt-in: DDS_BATTERY_TEST=1.
/// </summary>
public sealed class BatteryIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-battery-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Reads_the_battery_report()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_BATTERY_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_BATTERY_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(_data, noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var serial = Environment.GetEnvironmentVariable("DDS_TEST_SERIAL")
            ?? (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online).Serial;
        var service = new BatteryReportService(new AdbShell(host, log));

        var started = DateTime.UtcNow;
        var report = await service.GetReportAsync(serial, ct);
        var took = DateTime.UtcNow - started;
        var live = await service.GetLiveAsync(serial, ct);

        var b = report.Battery;
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"took {took.TotalSeconds:0.0}s; level {b.LevelPercent} {b.Status}; health {b.Health} {b.HealthPercent}%; cycles {b.CycleCount}; " +
            $"full {report.FullMah}/{report.DesignMah} mAh; verdict {report.Verdict}; current {live.CurrentMilliamps} mA, {live.Watts:0.00} W, charger {live.ChargerWatts} W; " +
            $"usage {(report.Usage is { } u ? $"{u.OnBattery} on battery, screen {u.ScreenOn}, {u.DischargeMah} mAh, {u.Apps.Count} apps, {u.Components.Count} parts, " +
                $"named {u.Apps.Count(a => report.PackagesByUid.ContainsKey(a.Uid ?? -1))}" : "none")}");

        Assert.NotNull(b.LevelPercent);
        Assert.NotNull(live.Battery.LevelPercent);
    }
}
