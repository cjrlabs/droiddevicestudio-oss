using System.Text.Json;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Commands;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// A real, encrypted backup of the first ready device into a temporary folder (deleted afterwards; nothing is printed),
/// a second run that must copy nothing, and a restore that only checks (all files are still on the device, so nothing
/// is written). Apps only with DDS_BACKUP_APPS=1 (exports every installed app). Opt-in: DDS_BACKUP_TEST=1.
/// </summary>
public sealed class BackupIntegrationTests : IDisposable
{
    private const string Password = "integration test";
    private readonly string _data = Directory.CreateTempSubdirectory("dds-backup-it-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task Backs_up_incrementally_and_restore_skips_what_is_there()
    {
        var artifacts = FindArtifacts();
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_BACKUP_TEST") != "1" || adbDir is null || artifacts is null)
        {
            Assert.Skip("build the companion, set DDS_BACKUP_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(Path.Combine(_data, "tools"), noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var serial = Environment.GetEnvironmentVariable("DDS_TEST_SERIAL")
            ?? (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online).Serial;
        var shell = new AdbShell(host, log);
        var transfer = new AppTransfer(shell);
        var messages = new MessagesService(shell);
        var backup = new BackupService(shell, new AppService(shell), transfer, new CompanionService(shell, transfer, new FilePackage(artifacts)), messages, new DeviceKeyResolver(shell), new DeviceSettingsService(shell), NullLogger<BackupService>.Instance);
        var withApps = Environment.GetEnvironmentVariable("DDS_BACKUP_APPS") == "1";
        var root = Path.Combine(_data, "Backups");
        var request = new BackupRequest(root, "Test device", null, null, new BackupFolderNames("Storage", "Apps", "Snapshots"),
            Media: true, OtherFiles: true, Apps: withApps, Contacts: true, Messages: true, Password);

        var first = await backup.BackupAsync(serial, request, null, ct);

        var folder = Assert.Single(BackupStore.List(root));
        var manifest = folder.Manifest;
        Assert.Equal(0, first.FilesFailed);
        Assert.Equal(first.FilesCopied, manifest.Files.Count);
        Assert.All(manifest.Files, f =>
        {
            var local = new FileInfo(Path.Combine(folder.Path, f.LocalPath));
            Assert.True(local.Exists, "file in the mirror");
            Assert.Equal(f.Size, local.Length);
        });
        Assert.Empty(Directory.EnumerateFiles(folder.Path, "*.part", SearchOption.AllDirectories));
        var snapshot = Assert.Single(manifest.Snapshots);
        Assert.True(snapshot.Encrypted);
        Assert.Empty(snapshot.Skipped);
        Assert.Equal((await messages.GetSmsAsync(serial, ct)).Count, snapshot.Sms);
        Assert.Equal((await messages.GetCallsAsync(serial, ct)).Count, snapshot.Calls);
        Assert.True(snapshot.Contacts > 0);
        if (withApps)
        {
            Assert.Equal(0, first.AppsFailed);
            Assert.All(manifest.Apps, a => Assert.True(File.Exists(Path.Combine(folder.Path, a.LocalPath))));
        }

        // Nothing readable on disk besides the vault; the vault opens with the password only.
        var snapshotFolder = Path.Combine(folder.Path, snapshot.Folder);
        Assert.False(File.Exists(Path.Combine(snapshotFolder, BackupFiles.Contacts)));
        await using (var vault = File.OpenRead(Path.Combine(snapshotFolder, BackupFiles.Vault)))
        {
            var personal = PersonalDataVault.Read(vault, Password);
            Assert.Equal(snapshot.Contacts, Core.Contacts.ContactParsers.CountVcards(System.Text.Encoding.UTF8.GetString(personal[BackupFiles.Contacts])));
            var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(personal[BackupFiles.Messages]));
            Assert.Equal(snapshot.Sms + snapshot.Mms, xml.Root!.Elements().Count());
        }

        // Second run: only what changed meanwhile (normally nothing).
        var second = await backup.BackupAsync(serial, request, null, ct);
        Assert.True(second.FilesCopied <= 2, $"{second.FilesCopied} copied again");
        Assert.Equal(2, BackupStore.List(root)[0].Manifest.Snapshots.Count);

        // Restore with the wrong password stops before anything happens.
        var reloaded = BackupStore.List(root)[0];
        await Assert.ThrowsAsync<VaultPasswordException>(() => backup.RestoreAsync(serial,
            new RestoreRequest(reloaded, reloaded.Manifest.Snapshots[^1], Files: true, Apps: false, Contacts: true, Messages: false, "wrong"), null, ct));

        // Restore of files: everything is still there, so nothing is written.
        var restore = await backup.RestoreAsync(serial, new RestoreRequest(reloaded, null, Files: true, Apps: false, Contacts: false, Messages: false, null), null, ct);
        Assert.Equal((0, reloaded.Manifest.Files.Count), (restore.FilesRestored, restore.FilesExisting));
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
