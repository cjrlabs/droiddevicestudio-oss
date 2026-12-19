using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Runs against the first Ready device of a locally running adb (adb.exe on PATH); skipped otherwise.
/// Asserts plausibility only and never prints personal values (IMEI, serial).
/// </summary>
public sealed class DeviceInfoIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-info-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Reads_plausible_details_from_a_connected_device()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (adbDir is null)
        {
            Assert.Skip("adb.exe not on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        // The developer override: use the installed adb instead of downloading.
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(_data, noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);

        var device = (await host.Client.GetDevicesAsync(ct)).FirstOrDefault(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online);
        if (device is null || string.IsNullOrEmpty(device.Serial))
        {
            Assert.Skip("no device with USB debugging allowed");
        }

        using var http = new HttpClient();
        using var names = new MarketingNameCatalog(_data, http, NullLogger<MarketingNameCatalog>.Instance);
        var service = new DeviceInfoService(new AdbShell(host, log), names, [new SamsungDetailsProvider()]);

        var details = await service.GetAsync(device.Serial, ct);

        Assert.NotNull(details.Identity.Model);
        Assert.NotNull(details.Identity.AndroidVersion);
        Assert.NotNull(details.Identity.SecurityPatch);
        Assert.NotNull(details.Storage);
        Assert.NotNull(details.Storage.NominalGigabytes);
        Assert.NotNull(details.Memory?.NominalGigabytes);
        Assert.NotNull(details.Battery?.LevelPercent);
        Assert.True(details.Imei.Imei1 is null || Parsers.IsValidImei(details.Imei.Imei1));
        Assert.True(details.Imei.Imei2 is null || Parsers.IsValidImei(details.Imei.Imei2));

        var summary = $"model={details.Identity.Model} name={details.Identity.MarketingName} android={details.Identity.AndroidVersion} "
            + $"patch={details.Identity.SecurityPatch} storage={details.Storage.NominalGigabytes}GB ram={details.Memory?.NominalGigabytes}GB "
            + $"battery={details.Battery?.LevelPercent}% health={details.Battery?.HealthPercent} cycles={details.Battery?.CycleCount} imei1={(details.Imei.Imei1 is null ? details.Imei.UnavailableReason?.ToString() : "valid")} "
            + $"imei2={(details.Imei.Imei2 is null ? "-" : "valid")} color={details.Samsung?.ColorName} region={details.Samsung?.SalesRegion} made={details.Samsung?.ManufacturedEstimate} "
            + $"commands={log.GetEntries().Count}";
        TestContext.Current.SendDiagnosticMessage(summary);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "dds-info-summary.txt"), summary, ct);

        // Diagnostics: crash list, opening one entry, and a few live log lines.
        var diagnostics = new DiagnosticsService(new AdbShell(host, log), TimeProvider.System);
        var reports = await diagnostics.GetCrashReportsAsync(device.Serial, ct);
        string? opened = null;
        if (reports.Count > 0)
        {
            opened = await diagnostics.GetCrashReportAsync(device.Serial, reports[0], ct);
            Assert.NotNull(opened);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var lines = 0;
        var parsed = 0;
        await foreach (var entry in diagnostics.StreamLogAsync(device.Serial, 20, limit.Token))
        {
            lines++;
            parsed += entry.Time is null ? 0 : 1;
            if (lines >= 20)
            {
                break;
            }
        }

        Assert.True(lines >= 10, $"only {lines} log lines");
        Assert.True(parsed >= lines / 2, $"only {parsed}/{lines} lines parsed");

        // Apps: every phone has dozens of system packages, each with a version.
        var apps = (await new AppService(new AdbShell(host, log)).GetPackagesAsync(device.Serial, ct)).Packages;
        Assert.True(apps.Count > 50, $"only {apps.Count} packages");
        Assert.Equal(apps.Count, apps.Select(a => a.PackageName).Distinct().Count());
        Assert.True(apps.Count(a => a.VersionCode is not null) > apps.Count * 9 / 10, "version codes missing");

        await File.AppendAllTextAsync(
            Path.Combine(Path.GetTempPath(), "dds-info-summary.txt"),
            $" | reports={reports.Count} kinds={string.Join(',', reports.Select(r => r.Kind).Distinct())} opened={opened?.Length} log={parsed}/{lines}"
            + $" | apps={apps.Count} user={apps.Count(a => !a.IsSystem)} updated={apps.Count(a => a.IsUpdatedSystem)} disabled={apps.Count(a => !a.IsEnabled)} sized={apps.Count(a => a.AppBytes is not null)}",
            ct);
    }
}
