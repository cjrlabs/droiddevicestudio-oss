using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Read-only: the battery report of the first ready device. Prints only numbers (no package names).
/// Opt-in: DDS_DUMP_TEST=1.
/// </summary>
public sealed class DumpIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-dump-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Reads_the_full_dump()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_DUMP_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_DUMP_TEST=1 and put adb.exe on PATH");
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
        var service = new DeviceDumpService(new AdbShell(host, log));

        var started = DateTime.UtcNow;
        var entries = await service.GetDumpAsync(serial, ct);
        var took = DateTime.UtcNow - started;

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"took {took.TotalSeconds:0.0}s; " + string.Join(", ", entries.GroupBy(e => e.Section).Select(g => $"{g.Key} {g.Count()}")) +
            "; hidden: " + string.Join(" ", entries.Where(e => e.IsPersonal).Select(e => $"{e.Section}:{e.Key}")));

        Assert.True(entries.Count > 500);
    }
}
