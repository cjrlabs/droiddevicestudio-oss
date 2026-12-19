using System.Text;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Round trip on the first ready device, only inside a fresh /sdcard/Download/dds-test-… folder that is deleted at
/// the end: upload a folder tree, list, create, rename, download, compare, delete. Opt-in: DDS_FILES_TEST=1.
/// </summary>
public sealed class FileServiceIntegrationTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("dds-files-").FullName;

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [Fact]
    public async Task Round_trip()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        if (Environment.GetEnvironmentVariable("DDS_FILES_TEST") != "1" || adbDir is null)
        {
            Assert.Skip("set DDS_FILES_TEST=1 and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(Path.Combine(_work, "data"), noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var serial = (await host.Client.GetDevicesAsync(ct)).First(d => d.State == AdvancedSharpAdbClient.Models.DeviceState.Online).Serial;
        var shell = new AdbShell(host, log);
        var files = new FileService(shell);

        // Local tree with the names that break things: spaces, umlauts, quote, $, a nested folder, 3 MB of data.
        var source = Directory.CreateDirectory(Path.Combine(_work, "up", "Ürlaub 'x' $HOME")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "Sub dir"));
        await File.WriteAllTextAsync(Path.Combine(source, "a b.txt"), "hallo ä", new UTF8Encoding(false), ct); // 8 bytes
        var big = new byte[3 * 1024 * 1024];
        new Random(7).NextBytes(big);
        await File.WriteAllBytesAsync(Path.Combine(source, "Sub dir", "big.bin"), big, ct);
        var mtime = new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(source, "a b.txt"), mtime);

        var volumes = await files.GetVolumesAsync(serial, ct);
        Assert.True(volumes[0] is { IsInternal: true, TotalBytes: > 0, FreeBytes: > 0 });

        var root = await files.CreateFolderAsync(serial, "/sdcard/Download", $"dds-test-{Guid.NewGuid():N}", ct);
        try
        {
            var reports = new List<FileTransferProgress>();
            var up = await files.UploadAsync(serial, [source], root, new SyncReporter(reports), ct);
            Assert.Equal(2, up.Files);
            Assert.Equal(big.Length + 8, up.Bytes);
            Assert.Equal(up.Bytes, reports[^1].Done);

            // Same folder again: gets " (2)" instead of mixing into the first.
            var again = await files.UploadAsync(serial, [source], root, null, ct);
            Assert.EndsWith("$HOME (2)", again.Target, StringComparison.Ordinal);

            var listing = await files.ListAsync(serial, up.Target, ct);
            Assert.Equal(["Sub dir", "a b.txt"], listing.Select(e => e.Name).Order(StringComparer.Ordinal));
            Assert.Equal(new DateTimeOffset(mtime), listing.Single(e => e.Name == "a b.txt").Modified);

            await Assert.ThrowsAsync<RemoteFileException>(() => files.CreateFolderAsync(serial, up.Target, "Sub dir", ct));
            var renamed = await files.RenameAsync(serial, RemoteFiles.Combine(up.Target, "a b.txt"), "renamed ö.txt", ct);
            var clash = await Assert.ThrowsAsync<RemoteFileException>(() => files.RenameAsync(serial, renamed, "Sub dir", ct));
            Assert.Equal(RemoteFileProblem.AlreadyExists, clash.Problem);

            var downloadTo = Directory.CreateDirectory(Path.Combine(_work, "down")).FullName;
            var folderEntry = (await files.ListAsync(serial, root, ct)).Single(e => e.Path == up.Target);
            var down = await files.DownloadAsync(serial, [folderEntry], downloadTo, null, ct);
            Assert.Equal(2, down.Files);
            Assert.Equal(big, await File.ReadAllBytesAsync(Path.Combine(down.Target, "Sub dir", "big.bin"), ct));
            Assert.Equal("hallo ä", await File.ReadAllTextAsync(Path.Combine(down.Target, "renamed ö.txt"), ct));
            Assert.Equal(mtime, File.GetLastWriteTimeUtc(Path.Combine(down.Target, "renamed ö.txt")));
            Assert.Empty(Directory.GetFiles(downloadTo, "*.part", SearchOption.AllDirectories));
        }
        finally
        {
            await files.DeleteAsync(serial, [root], CancellationToken.None);
        }

        await Assert.ThrowsAsync<RemoteFileException>(() => files.ListAsync(serial, root, ct));
        Assert.Throws<ArgumentException>(() => files.DeleteAsync(serial, ["/sdcard"], ct).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => files.DeleteAsync(serial, ["/system/bin"], ct).GetAwaiter().GetResult());
    }

    private sealed class SyncReporter(List<FileTransferProgress> reports) : IProgress<FileTransferProgress>
    {
        public void Report(FileTransferProgress value) => reports.Add(value);
    }
}
