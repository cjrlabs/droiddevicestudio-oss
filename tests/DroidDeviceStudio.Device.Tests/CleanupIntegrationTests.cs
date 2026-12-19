using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// The cleanup scan of the first ready device. Only reads; deletes and clears nothing.
/// Prints only counts and sizes, no file names. Opt-in: DDS_CLEANUP_TEST=1.
/// </summary>
public sealed class CleanupIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-cleanup-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Finds_cleanup_candidates()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_CLEANUP_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_CLEANUP_TEST=1 and put adb.exe on PATH");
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
        var service = new StorageCleanupService(new AdbShell(host, log), null!);

        var started = DateTime.UtcNow;
        var scan = await service.ScanAsync(serial, ct);
        var took = DateTime.UtcNow - started;

        static string Mb(long bytes) => $"{bytes / 1e6:0}";
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"took {took.TotalSeconds:0.0}s; apks {scan.Apks.Count} ({Mb(scan.Apks.Sum(f => f.Bytes))} MB); large {scan.LargeFiles.Count} ({Mb(scan.LargeFiles.Sum(f => f.Bytes))} MB); " +
            $"thumbnail folders {scan.Thumbnails.Count} ({Mb(scan.ThumbnailBytes)} MB); large folders: {string.Join(" ", scan.LargeFiles.Select(f => f.Folder.Split('/')[0]).Distinct())}");

        Assert.All(scan.LargeFiles, f => Assert.StartsWith("/sdcard/", f.Path, StringComparison.Ordinal));
    }
}
