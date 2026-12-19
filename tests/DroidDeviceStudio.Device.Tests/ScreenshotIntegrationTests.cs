using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Takes a screenshot of the first ready device and checks it is a PNG; the image itself is never written to disk
/// (it can show private content). Opt-in: set DDS_SCREENSHOT_TEST=1 and put adb.exe on PATH.
/// </summary>
public sealed class ScreenshotIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-screenshot-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Captures_a_png()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_SCREENSHOT_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_SCREENSHOT_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(_data, noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var device = (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online);
        var shell = new AdbShell(host, log);

        var started = DateTime.Now;
        var png = await new ScreenshotService(shell).CaptureAsync(device.Serial, ct);
        var elapsed = DateTime.Now - started;

        Assert.True(ScreenshotService.IsPng(png));
        Assert.Empty((await shell.RunAsync(device.Serial, "ls /data/local/tmp | grep dds-screen", ct)).Output.Trim());

        // IHDR: width and height, big-endian, at bytes 16..23.
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "dds-screenshot-summary.txt"),
            $"{width}x{height}, {png.Length / 1e6:0.00} MB, {elapsed.TotalMilliseconds:0} ms", ct);
    }
}
