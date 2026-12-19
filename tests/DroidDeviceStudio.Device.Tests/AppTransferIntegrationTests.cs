using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Exports apps from the first ready device (read-only on the device). Opt-in: set DDS_EXPORT_TEST to a
/// comma-separated list of package names, e.g. "com.google.android.apps.magazines,com.sec.android.app.popupcalculator".
/// </summary>
public sealed class AppTransferIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-transfer-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Exports_single_and_split_apps()
    {
        var packages = Environment.GetEnvironmentVariable("DDS_EXPORT_TEST")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (packages is not { Length: > 0 } || adbDir is null)
        {
            Assert.Skip("set DDS_EXPORT_TEST and put adb.exe on PATH");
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
        var list = await new AppService(shell).GetPackagesAsync(device.Serial, ct);
        var transfer = new AppTransfer(shell);
        var summary = new List<string>();

        foreach (var name in packages)
        {
            var app = list.Packages.Single(p => p.PackageName == name);
            // A folder with umlauts, like a Windows user name "Jürgen".
            var target = Path.Combine(Directory.CreateDirectory(Path.Combine(_data, "Jürgen")).FullName, $"{name}.{(app.Splits.Count > 1 ? "apks" : "apk")}");
            var reports = 0;
            var last = 0.0;
            await transfer.ExportAsync(device.Serial, app, target, new SyncProgress(p => { reports++; last = p.Fraction ?? last; }), ct);

            Assert.True(File.Exists(target));
            Assert.False(File.Exists(target + ".part"));
            if (app.Splits.Count > 1)
            {
                await using var stream = File.OpenRead(target);
                var content = ApkFiles.Inspect(stream);
                Assert.Equal(app.Splits.Count, content.ApkEntries.Count);
                Assert.Contains("base.apk", content.ApkEntries);
            }
            else
            {
                // An APK is a zip starting with "PK".
                var head = new byte[2];
                await using var stream = File.OpenRead(target);
                await stream.ReadExactlyAsync(head, ct);
                Assert.Equal("PK"u8.ToArray(), head);
            }

            summary.Add($"{name}: {new FileInfo(target).Length / 1e6:0.0} MB, splits={app.Splits.Count}, progress reports={reports}, last={last:0.00}");
        }

        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "dds-export-summary.txt"), string.Join(Environment.NewLine, summary), ct);
    }

    /// <summary>Synchronous IProgress: Progress&lt;T&gt; would post to a thread pool and race the asserts.</summary>
    private sealed class SyncProgress(Action<AppTransferProgress> report) : IProgress<AppTransferProgress>
    {
        public void Report(AppTransferProgress value) => report(value);
    }
}
