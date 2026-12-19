using System.Text.Json;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Read-only: lists the photos and videos of the first ready device and fetches thumbnails through the companion
/// (installed from artifacts/companion/ if needed). Opt-in: DDS_MEDIA_TEST=1.
/// </summary>
public sealed class MediaIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-media-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Lists_and_thumbnails()
    {
        var artifacts = FindArtifacts();
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_MEDIA_TEST") != "1" || adbDir is null || artifacts is null)
        {
            Assert.Skip("build the companion, set DDS_MEDIA_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(_data, noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var serial = (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online).Serial;
        var shell = new AdbShell(host, log);
        var companion = new CompanionService(shell, new AppTransfer(shell), new FilePackage(artifacts));
        var media = new MediaService(shell, new FileService(shell), companion);

        var items = await media.ListAsync(serial, ct);
        var rows = (await shell.RunAsync(serial, "content query --uri content://media/external/images/media --projection _id", ct)).Output
            .Split('\n').Count(l => l.StartsWith("Row:", StringComparison.Ordinal));
        Assert.True(items.Count(i => i.Kind == MediaKind.Image) >= rows - 1); // other users' items are dropped
        Assert.Equal(items.OrderByDescending(i => i.Date).ThenByDescending(i => i.Id), items);
        Assert.All(items, i => Assert.True(i.Path.StartsWith("/sdcard/", StringComparison.Ordinal) || i.Path.StartsWith("/storage/", StringComparison.Ordinal)));

        var images = items.Where(i => i.Kind == MediaKind.Image).Take(50).Select(i => i.Id).ToList();
        if (images.Count == 0)
        {
            return;
        }

        var thumbs = await companion.GetThumbnailsAsync(serial, video: false, images, 256, ct);
        Assert.True(thumbs.Count >= images.Count * 9 / 10);
        Assert.All(thumbs.Values, jpeg => Assert.Equal([0xFF, 0xD8], jpeg[..2]));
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
