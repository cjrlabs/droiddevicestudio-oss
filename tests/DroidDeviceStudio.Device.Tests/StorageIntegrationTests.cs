using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// The storage breakdown of the first ready device. Only measures (Android's own storage job is started once).
/// Prints only category totals, no folder or app names. Opt-in: DDS_STORAGE_TEST=1.
/// </summary>
public sealed class StorageIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-storage-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Breaks_down_the_storage()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_STORAGE_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_STORAGE_TEST=1 and put adb.exe on PATH");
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
        var service = new StorageBreakdownService(new AdbShell(host, log));

        var started = DateTime.UtcNow;
        var result = await service.AnalyzeAsync(serial, ct);
        var took = DateTime.UtcNow - started;

        static string Gb(long bytes) => $"{bytes / 1e9:0.00}";
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"took {took.TotalSeconds:0.0}s, fresh {result.Fresh}; used {Gb(result.Storage.UsedBytes)} of {Gb(result.Storage.TotalBytes)} GB; " +
            string.Join(", ", result.Categories.Select(c => $"{c.Key} {Gb(c.Value)}")) +
            $"; cache {Gb(result.CacheBytes)}; {result.Folders.Count} folders, {result.Apps.Count} apps");

        Assert.NotEmpty(result.Apps);
        Assert.True(result.Categories.Values.Sum() >= result.Storage.UsedBytes * 0.95);
    }
}
