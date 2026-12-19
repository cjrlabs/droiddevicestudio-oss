using System.Globalization;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

/// <summary>
/// Device → device with two connected phones, only with test files in a fresh /sdcard/Download/dds-transfer-test-…
/// folder (removed on both phones afterwards): plan, copy, compare size and time, and a second plan that finds them
/// on the target. Apps, contacts and messages are not touched. Nothing about the phones' own files is printed.
/// Opt-in: DDS_TRANSFER_TEST=1, DDS_TRANSFER_SOURCE and DDS_TRANSFER_TARGET (serials).
/// </summary>
public sealed class TransferIntegrationTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("dds-transfer-it-").FullName;

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [Fact]
    public async Task Files_go_from_one_phone_to_the_other()
    {
        var adbDir = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "adb.exe")));
        var source = Environment.GetEnvironmentVariable("DDS_TRANSFER_SOURCE");
        var target = Environment.GetEnvironmentVariable("DDS_TRANSFER_TARGET");
        if (Environment.GetEnvironmentVariable("DDS_TRANSFER_TEST") != "1" || adbDir is null || source is null || target is null)
        {
            Assert.Skip("set DDS_TRANSFER_TEST=1, DDS_TRANSFER_SOURCE, DDS_TRANSFER_TARGET and put adb.exe on PATH");
        }

        var ct = TestContext.Current.CancellationToken;
        var log = new CommandLog();
        Environment.SetEnvironmentVariable(PlatformToolsProvider.OverrideVariable, adbDir);
        using var noDownload = new HttpClient();
        var tools = new PlatformToolsProvider(Path.Combine(_work, "tools"), noDownload, NullLogger<PlatformToolsProvider>.Instance);
        using var host = new AdbHost(tools, new ProcessCommandRunner(log, NullLogger<ProcessCommandRunner>.Instance), NullLogger<AdbHost>.Instance);
        await host.StartAsync(ct);
        var shell = new AdbShell(host, log);
        var appTransfer = new AppTransfer(shell);
        var service = new DeviceTransferService(shell, new FileService(shell), new AppService(shell), appTransfer,
            new CompanionService(shell, appTransfer, new NoPackage()), new MessagesService(shell), NullLogger<DeviceTransferService>.Instance);

        var folder = $"/sdcard/Download/dds-transfer-test-{Guid.NewGuid():N}";
        var files = new (string Path, byte[] Content)[]
        {
            ($"{folder}/Ürlaub 'x' $HOME.txt", "hallo ä"u8.ToArray()),
            ($"{folder}/Sub dir/big.bin", RandomBytes(3 * 1024 * 1024)),
            ($"{folder}/photo.jpg", RandomBytes(4096)),
        };
        var mtime = new DateTimeOffset(2024, 5, 6, 7, 8, 10, TimeSpan.Zero);
        try
        {
            foreach (var (path, content) in files)
            {
                await shell.RunAsync(source, $"mkdir -p {RemoteFiles.Quote(path[..path.LastIndexOf('/')])}", ct);
                await shell.PushAsync(source, new MemoryStream(content), path, null, ct, mtime);
            }

            var plan = await service.PlanAsync(source, target, ct);
            Assert.True(plan.FilesExisting >= 0);
            var ours = plan with
            {
                Media = [.. plan.Media.Where(f => f.Path.StartsWith(folder + "/", StringComparison.Ordinal))],
                OtherFiles = [.. plan.OtherFiles.Where(f => f.Path.StartsWith(folder + "/", StringComparison.Ordinal))],
            };
            Assert.Equal([$"{folder}/photo.jpg"], ours.Media.Select(f => f.Path));
            Assert.Equal(2, ours.OtherFiles.Count);
            Assert.Equal(files.Sum(f => (long)f.Content.Length), ours.MediaBytes + ours.OtherBytes);

            var reports = new List<TransferProgress>();
            var result = await service.TransferAsync(ours, new TransferRequest(true, true, false, false, false), new SyncReporter(reports), ct);
            Assert.Equal(3, result.FilesCopied);
            Assert.Equal(0, result.FilesFailed);
            Assert.Empty(result.Skipped);
            Assert.Equal(ours.MediaBytes + ours.OtherBytes, reports.Last(r => r.Stage == TransferStage.Files).Done);

            foreach (var (path, content) in files)
            {
                var stat = (await shell.RunAsync(target, $"stat -c '%s %Y' {RemoteFiles.Quote(path)}", ct)).Output.Trim();
                Assert.Equal($"{content.Length} {mtime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}", stat);
                using var copy = new MemoryStream();
                await shell.PullAsync(target, path, copy, null, ct);
                Assert.Equal(content, copy.ToArray());
            }

            // Second plan: everything is there now.
            var again = await service.PlanAsync(source, target, ct);
            Assert.DoesNotContain(again.Media.Concat(again.OtherFiles), f => f.Path.StartsWith(folder + "/", StringComparison.Ordinal));
            Assert.Equal(plan.FilesExisting + 3, again.FilesExisting);
        }
        finally
        {
            foreach (var serial in new[] { source, target })
            {
                await shell.RunAsync(serial, $"rm -rf {RemoteFiles.Quote(folder)}", CancellationToken.None);
                await shell.RunAsync(serial, $"am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d {RemoteFiles.Quote("file://" + folder + "/photo.jpg")}", CancellationToken.None);
            }
        }
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        return bytes;
    }

    private sealed class SyncReporter(List<TransferProgress> reports) : IProgress<TransferProgress>
    {
        public void Report(TransferProgress value) => reports.Add(value);
    }

    private sealed class NoPackage : ICompanionPackage
    {
        public bool IsAvailable => false;

        public long VersionCode => 0;

        public Stream Open() => throw new InvalidOperationException();
    }
}
