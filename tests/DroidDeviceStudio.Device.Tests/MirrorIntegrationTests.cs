using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Adb.Scrcpy;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Mirroring;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Downloads the pinned scrcpy, opens the mirror window of the first ready device with a recording for a few seconds,
/// then closes it like the Stop button does. The recording must be a complete MP4. Opt-in: DDS_MIRROR_TEST=1 (a
/// window shows up on the desktop).
/// </summary>
public sealed class MirrorIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-mirror-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
#pragma warning disable SYSLIB1054 // Test only, not AOT.
    private static extern bool SetProcessDpiAwarenessContext(nint context);
#pragma warning restore SYSLIB1054

    [Fact]
    public async Task Mirrors_records_and_closes_cleanly()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_MIRROR_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_MIRROR_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var http = new HttpClient();
        var tools = new PlatformToolsProvider(_data, http, NullLogger<PlatformToolsProvider>.Instance);
        var runner = new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance);
        using var host = new AdbHost(tools, runner, NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var serial = (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online).Serial;

        // Like the app (Avalonia is per-monitor DPI aware): window positions in physical pixels.
        SetProcessDpiAwarenessContext(-4);
        var mirror = new MirrorService(new ScrcpyProvider(_data, http, NullLogger<ScrcpyProvider>.Instance), tools, runner, new Win32WindowTracker());
        await mirror.PrepareAsync(null, ct);
        Assert.True(mirror.IsReady);

        var video = Path.Combine(_data, "rec", "test.mp4");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(6));
        var asked = new WindowBounds(200, 150, 360, 720);
        var result = await mirror.RunAsync(serial, new MirrorOptions("DDS test", Audio: false, RecordPath: video, Quality: MirrorQuality.Saver, Window: asked), stop.Token);

        Assert.Equal(MirrorEnd.Closed, result.End);
        // Same coordinates in and out (DPI included), so a saved position comes back; scrcpy may trim one side to the
        // screen's aspect ratio (no black bars).
        Assert.NotNull(result.Window);
        Assert.Equal((asked.X, asked.Y), (result.Window.X, result.Window.Y));
        Assert.True(result.Window.Width == asked.Width || result.Window.Height == asked.Height, result.Window.ToString());
        var bytes = await File.ReadAllBytesAsync(video, ct);
        Assert.True(bytes.Length > 10_000, $"{bytes.Length} bytes");
        Assert.True(bytes.AsSpan().IndexOf("moov"u8) >= 0, "the MP4 was not finished (no moov box)");
        Assert.Contains(log.GetEntries(serial), r => r.CommandLine.StartsWith("scrcpy.exe", StringComparison.Ordinal) && r.ExitCode == 0);
    }
}
