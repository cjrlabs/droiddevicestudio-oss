using System.Text.Json;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Companion;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Removes the companion from the first ready device, lets the service install it again and reads labels and
/// icons. Opt-in: build it first (pwsh build/build-companion.ps1 -Dev), then set DDS_COMPANION_TEST=1.
/// </summary>
public sealed class CompanionIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-companion-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Installs_and_answers()
    {
        var artifacts = FindArtifacts();
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_COMPANION_TEST") != "1" || adbDir is null || artifacts is null)
        {
            Assert.Skip("build the companion, set DDS_COMPANION_TEST=1 and put adb.exe on PATH");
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
        var service = new CompanionService(shell, new AppTransfer(shell), new FilePackage(artifacts));

        await shell.RunAsync(device.Serial, $"pm uninstall {CompanionParsers.PackageName}", ct);
        Assert.Equal(CompanionSetup.Installed, await service.EnsureAsync(device.Serial, ct));
        Assert.Equal(CompanionSetup.Ready, await service.EnsureAsync(device.Serial, ct));

        var labels = await service.GetAppsAsync(device.Serial, null, ct);
        var packages = (await shell.RunAsync(device.Serial, "pm list packages", ct)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.Equal(packages, labels.Count);
        Assert.All(labels, a => Assert.Null(a.IconPng));

        var icons = await service.GetAppsAsync(device.Serial, 48, ct);
        Assert.True(icons.Count(a => a.IconPng is { Length: > 8 }) > icons.Count * 9 / 10);
    }

    private static string? FindArtifacts()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "artifacts", "companion");
            if (File.Exists(Path.Combine(candidate, "dds-companion.apk")))
            {
                return candidate;
            }
        }

        return null;
    }

    private sealed class FilePackage(string folder) : ICompanionPackage
    {
        public bool IsAvailable => true;

        public long VersionCode { get; } = JsonElement.Parse(File.ReadAllText(Path.Combine(folder, "dds-companion.json"))).GetProperty("versionCode").GetInt64();

        public Stream Open() => File.OpenRead(Path.Combine(folder, "dds-companion.apk"));
    }
}
