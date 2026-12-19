using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Companion;
using DroidDeviceStudio.Core.Files;
using DroidDeviceStudio.Core.Media;

namespace DroidDeviceStudio.Device;

/// <summary>
/// Photos and videos as the device's gallery sees them (MediaStore, read by the adb shell). Copying and deleting go
/// through <see cref="IFileService"/>, with all its guards; MediaStore follows file changes by itself (Android 11+).
/// </summary>
public interface IMediaService
{
    /// <summary>All photos and videos of the primary user, newest first.</summary>
    Task<IReadOnlyList<MediaItem>> ListAsync(string serial, CancellationToken cancellationToken);

    Task<FileTransferResult> DownloadAsync(string serial, IReadOnlyList<MediaItem> items, string localFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Copies photos and videos into <see cref="MediaService.ImportFolder"/> (created when missing).</summary>
    Task<FileTransferResult> UploadAsync(string serial, IReadOnlyList<string> localFiles,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken);

    Task DeleteAsync(string serial, IReadOnlyList<MediaItem> items, CancellationToken cancellationToken);

    /// <summary>
    /// Into the system trash (Android 11+), or back out of it. Returns the items Android refused; throws when it
    /// refused all of them.
    /// </summary>
    Task<IReadOnlyList<MediaItem>> TrashAsync(string serial, IReadOnlyList<MediaItem> items, bool trashed, CancellationToken cancellationToken);
}

public sealed class MediaService(IAdbShell shell, IFileService files, ICompanionService companion) : IMediaService
{
    /// <summary>Where copied photos land: own album in the gallery, easy to find and to remove again.</summary>
    public const string ImportFolder = "/sdcard/Pictures/DroidDevice Studio";

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromMinutes(2);

    public async Task<IReadOnlyList<MediaItem>> ListAsync(string serial, CancellationToken cancellationToken)
    {
        var images = (await shell.RunAsync(serial, MediaParsers.QueryCommand(MediaKind.Image), cancellationToken, QueryTimeout).ConfigureAwait(false)).Output;
        var videos = (await shell.RunAsync(serial, MediaParsers.QueryCommand(MediaKind.Video), cancellationToken, QueryTimeout).ConfigureAwait(false)).Output;
        if (CompanionParsers.IsContentMissing(images) && companion.IsAvailable)
        {
            // No "content" command on this system (AYN Thor): the companion reads MediaStore with its media permission.
            var (imageUri, imageColumns) = MediaParsers.Query(MediaKind.Image);
            var (videoUri, videoColumns) = MediaParsers.Query(MediaKind.Video);
            images = await companion.QueryAsAppAsync(serial, imageUri, imageColumns, cancellationToken, QueryTimeout).ConfigureAwait(false);
            videos = await companion.QueryAsAppAsync(serial, videoUri, videoColumns, cancellationToken, QueryTimeout).ConfigureAwait(false);
        }

        return [.. MediaParsers.Parse(images, MediaKind.Image)
            .Concat(MediaParsers.Parse(videos, MediaKind.Video))
            .OrderByDescending(m => m.Date)
            .ThenByDescending(m => m.Id)];
    }

    public Task<FileTransferResult> DownloadAsync(string serial, IReadOnlyList<MediaItem> items, string localFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        return files.DownloadAsync(serial, [.. items.Select(Entry)], localFolder, progress, cancellationToken);
    }

    public async Task<FileTransferResult> UploadAsync(string serial, IReadOnlyList<string> localFiles,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(localFiles);
        try
        {
            await files.CreateFolderAsync(serial, RemoteFiles.Parent(ImportFolder), RemoteFiles.NameOf(ImportFolder), cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteFileException ex) when (ex.Problem == RemoteFileProblem.AlreadyExists)
        {
        }

        return await files.UploadAsync(serial, localFiles, ImportFolder, progress, cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteAsync(string serial, IReadOnlyList<MediaItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        return files.DeleteAsync(serial, [.. items.Select(i => i.Path)], cancellationToken);
    }

    public async Task<IReadOnlyList<MediaItem>> TrashAsync(string serial, IReadOnlyList<MediaItem> items, bool trashed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        var failed = new List<MediaItem>();

        // About 200 characters per item: batches keep the shell line short.
        foreach (var batch in items.Chunk(TrashBatch))
        {
            var result = await shell.RunAsync(serial, MediaParsers.TrashCommand(batch, trashed), CancellationToken.None, QueryTimeout).ConfigureAwait(false);
            var refused = MediaParsers.ParseTrashFailures(result.Output);
            failed.AddRange(batch.Where(i => refused.Contains(i.Id)));
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (items.Count > 0 && failed.Count == items.Count)
        {
            throw new InvalidOperationException("The media provider refused every item.");
        }

        return failed;
    }

    private const int TrashBatch = 100;

    private static RemoteEntry Entry(MediaItem item) => new(item.Name, item.Path, RemoteEntryKind.File, item.Size, item.Date);
}
