using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

public interface IStorageBreakdownService
{
    /// <summary>
    /// Asks Android to re-measure the apps, measures the folders of the internal storage and puts both together.
    /// Takes a few seconds (the folders are measured file by file).
    /// </summary>
    Task<StorageBreakdown> AnalyzeAsync(string serial, CancellationToken cancellationToken);
}

public sealed class StorageBreakdownService(IAdbShell shell) : IStorageBreakdownService
{
    private static readonly TimeSpan RefreshWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RefreshPoll = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan FoldersTimeout = TimeSpan.FromMinutes(3);

    public async Task<StorageBreakdown> AnalyzeAsync(string serial, CancellationToken cancellationToken)
    {
        // Both take seconds and don't depend on each other.
        var refresh = RefreshAppSizesAsync(serial, cancellationToken);
        var folders = shell.RunAsync(serial, StorageBreakdownParsers.FoldersCommand, cancellationToken, FoldersTimeout);
        var fresh = await refresh.ConfigureAwait(false);
        var (list, loose) = StorageBreakdownParsers.ParseFolders((await folders.ConfigureAwait(false)).Output);

        var disk = (await shell.RunAsync(serial, "dumpsys diskstats", cancellationToken).ConfigureAwait(false)).Output;
        var storage = Parsers.ParseDiskstats(disk) ?? throw new InvalidOperationException("dumpsys diskstats didn't report the storage size.");
        return StorageBreakdownParsers.Combine(storage, AppParsers.ParseAppSizes(disk), list, loose, fresh);
    }

    /// <returns>False when Android's job couldn't be started or didn't finish in time (the numbers are then older).</returns>
    private async Task<bool> RefreshAppSizesAsync(string serial, CancellationToken cancellationToken)
    {
        var started = await shell.RunAsync(serial, StorageBreakdownParsers.RefreshCommand, cancellationToken).ConfigureAwait(false);
        if (!StorageBreakdownParsers.RefreshStarted(started.Output))
        {
            return false;
        }

        var deadline = DateTime.UtcNow + RefreshWait;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(RefreshPoll, cancellationToken).ConfigureAwait(false);
            var state = await shell.RunAsync(serial, StorageBreakdownParsers.RefreshStateCommand, cancellationToken).ConfigureAwait(false);
            if (!StorageBreakdownParsers.IsRefreshRunning(state.Output))
            {
                return true;
            }
        }

        return false;
    }
}
