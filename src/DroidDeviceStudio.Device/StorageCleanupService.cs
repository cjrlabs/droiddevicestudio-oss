using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

public interface IStorageCleanupService
{
    /// <summary>Installation files, large files and thumbnail folders in the internal storage. Only reads.</summary>
    Task<CleanupScan> ScanAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Clears the caches of all apps (Android decides what to keep). Touches no personal data.</summary>
    Task TrimCachesAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Deletes files or thumbnail folders of the internal storage, after the user confirmed it.</summary>
    Task DeleteAsync(string serial, IReadOnlyList<string> paths, CancellationToken cancellationToken);
}

public sealed class StorageCleanupService(IAdbShell shell, IFileService files) : IStorageCleanupService
{
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan TrimTimeout = TimeSpan.FromMinutes(2);

    public async Task<CleanupScan> ScanAsync(string serial, CancellationToken cancellationToken)
        => StorageCleanupParsers.ParseScan((await shell.RunAsync(serial, StorageCleanupParsers.ScanCommand, cancellationToken, ScanTimeout).ConfigureAwait(false)).Output);

    public async Task TrimCachesAsync(string serial, CancellationToken cancellationToken)
    {
        var result = await shell.RunAsync(serial, StorageCleanupParsers.TrimCachesCommand, cancellationToken, TrimTimeout).ConfigureAwait(false);
        if (!StorageCleanupParsers.TrimSucceeded(result.Output))
        {
            throw new InvalidOperationException("pm trim-caches failed: " + result.Output.Trim());
        }
    }

    public Task DeleteAsync(string serial, IReadOnlyList<string> paths, CancellationToken cancellationToken)
        => files.DeleteAsync(serial, paths, cancellationToken);
}
