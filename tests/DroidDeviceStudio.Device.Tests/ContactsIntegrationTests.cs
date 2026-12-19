using System.Text.Json;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Read-only: lists the contacts of the first ready device through the companion (installed from artifacts/companion/
/// if needed), fetches vCards and photos. Nothing is printed or kept. Opt-in: DDS_CONTACTS_TEST=1.
/// </summary>
public sealed class ContactsIntegrationTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-contacts-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Lists_contacts_vcards_and_photos()
    {
        var artifacts = FindArtifacts();
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_CONTACTS_TEST") != "1" || adbDir is null || artifacts is null)
        {
            Assert.Skip("build the companion, set DDS_CONTACTS_TEST=1 and put adb.exe on PATH");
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

        var contacts = await companion.GetContactsAsync(serial, ct);
        var rows = (await shell.RunAsync(serial, "content query --uri content://com.android.contacts/contacts --projection _id", ct)).Output
            .Split('\n').Count(l => l.StartsWith("Row:", StringComparison.Ordinal));
        Assert.Equal(rows, contacts.Count);
        Assert.Equal(contacts.Count, contacts.Select(c => c.Id).Distinct().Count());
        if (contacts.Count == 0)
        {
            return;
        }

        var ids = contacts.Take(30).Select(c => c.Id).ToList();
        var done = new List<int>();
        var vcards = await companion.GetVcardsAsync(serial, ids, new SyncProgress(done), ct);
        Assert.True(vcards.Count >= ids.Count * 9 / 10, $"{vcards.Count} of {ids.Count}");
        Assert.All(vcards.Values, v => Assert.StartsWith("BEGIN:VCARD", v.TrimStart(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ids.Count, done[^1]);

        var withPhoto = contacts.Where(c => c.HasPhoto).Select(c => c.Id).Take(10).ToList();
        var photos = await companion.GetContactPhotosAsync(serial, withPhoto, 96, ct);
        Assert.Equal(withPhoto.Count, photos.Count);
        Assert.All(photos.Values, jpeg => Assert.Equal([0xFF, 0xD8], jpeg[..2]));
    }

    private sealed class SyncProgress(List<int> values) : IProgress<int>
    {
        public void Report(int value) => values.Add(value);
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
