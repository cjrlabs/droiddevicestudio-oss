using System.Collections.Concurrent;
using DroidDeviceStudio.Core.Files;
using DroidDeviceStudio.Core.Media;
using DroidDeviceStudio.Device;
using Windows.Devices.Portable;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace DroidDeviceStudio.Mtp;

/// <summary>
/// Photos and videos over MTP. Without the shell there is no MediaStore: the camera and picture folders are walked
/// instead (DCIM, Pictures, Movies, Download on every storage), pictures come from Windows' thumbnail cache, deleting
/// is permanent (MTP has no trash).
/// </summary>
public sealed class MtpMediaSource(MtpDevice device) : IMediaSource
{
    /// <summary>Folders of the storage root that hold photos and videos. Matched case-insensitively.</summary>
    private static readonly string[] MediaFolders = ["DCIM", "Pictures", "Movies", "Download"];

    private const int MaxDepth = 6;
    private const int Parallel = 6;

    private readonly ConcurrentDictionary<long, StorageFile> _files = new();

    public string Key => "mtp:" + device.Id;

    public string? Serial => null;

    public string? MtpName => device.Name;

    public bool HasPictures => true;

    public bool HasTrash => false;

    public async Task<IReadOnlyList<MediaItem>> ListAsync(CancellationToken cancellationToken)
    {
        var root = StorageDevice.FromId(device.Id);
        var storages = await root.GetFoldersAsync().AsTask(cancellationToken).ConfigureAwait(false);
        if (storages.Count == 0)
        {
            throw new MediaSourceLockedException();
        }

        var found = new List<(StorageFile File, string Path, string Album)>();
        foreach (var storage in storages)
        {
            var top = await storage.GetFoldersAsync().AsTask(cancellationToken).ConfigureAwait(false);
            foreach (var folder in top.Where(f => MediaFolders.Contains(f.Name, StringComparer.OrdinalIgnoreCase)))
            {
                await WalkAsync(folder, storage.Name + "/" + folder.Name, 1, found, cancellationToken).ConfigureAwait(false);
            }
        }

        _files.Clear();
        var items = new MediaItem?[found.Count];
        using var gate = new SemaphoreSlim(Parallel);
        await Task.WhenAll(found.Select(async (entry, index) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var props = await entry.File.GetBasicPropertiesAsync().AsTask(cancellationToken).ConfigureAwait(false);
                var id = StableId(entry.Path);
                var date = props.DateModified.Year > 1980 ? props.DateModified : entry.File.DateCreated;
                items[index] = new MediaItem(id, KindOf(entry.File.Name), entry.Path, entry.File.Name, entry.Album, (long)props.Size, date, 0, 0, null);
                _files[id] = entry.File;
            }
#pragma warning disable CA1031 // One unreadable file must not cost the whole list.
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        return [.. items.OfType<MediaItem>().OrderByDescending(i => i.Date).ThenByDescending(i => i.Id)];
    }

    private static async Task WalkAsync(StorageFolder folder, string path, int depth, List<(StorageFile, string, string)> found, CancellationToken cancellationToken)
    {
        var items = await folder.GetItemsAsync().AsTask(cancellationToken).ConfigureAwait(false);
        foreach (var item in items)
        {
            // Hidden folders: thumbnails caches (.thumbnails), trash (.trashed-…), app data.
            if (item.Name.StartsWith('.'))
            {
                continue;
            }

            if (item is StorageFile file && MediaParsers.IsMediaFile(file.Name))
            {
                found.Add((file, path + "/" + file.Name, folder.Name));
            }
            else if (item is StorageFolder sub && depth < MaxDepth)
            {
                await WalkAsync(sub, path + "/" + sub.Name, depth + 1, found, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Ids from the path (FNV-1a, positive): the page keeps pictures per id across refreshes, so the same file must
    /// keep its id and another file must not inherit it.
    /// </summary>
    internal static long StableId(string path)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in path)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return (long)(hash & long.MaxValue) | 1;
    }

    private static MediaKind KindOf(string name)
        => Path.GetExtension(name).TrimStart('.').ToUpperInvariant() is "MP4" or "MOV" or "M4V" or "3GP" or "MKV" or "WEBM" or "AVI"
            ? MediaKind.Video
            : MediaKind.Image;

    public async Task<IReadOnlyDictionary<long, byte[]>> GetPicturesAsync(MediaKind kind, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new ConcurrentDictionary<long, byte[]>();
        using var gate = new SemaphoreSlim(Parallel);
        await Task.WhenAll(ids.Select(async id =>
        {
            if (!_files.TryGetValue(id, out var file))
            {
                return;
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (await PictureAsync(file, size, cancellationToken).ConfigureAwait(false) is { } jpeg)
                {
                    result[id] = jpeg;
                }
            }
#pragma warning disable CA1031 // No picture for this one; the tile keeps its icon.
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Windows' thumbnail, re-encoded as JPEG at most <paramref name="size"/> pixels: the raw thumbnail is often an
    /// uncompressed bitmap (about 150 KB for 256 px), too much to keep for thousands of tiles.
    /// </summary>
    private static async Task<byte[]?> PictureAsync(StorageFile file, int size, CancellationToken cancellationToken)
    {
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, (uint)size, ThumbnailOptions.ResizeThumbnail).AsTask(cancellationToken).ConfigureAwait(false);
        if (thumbnail is null || thumbnail.Size == 0)
        {
            return null;
        }

        var decoder = await BitmapDecoder.CreateAsync(thumbnail).AsTask(cancellationToken).ConfigureAwait(false);
        using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore).AsTask(cancellationToken).ConfigureAwait(false);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output).AsTask(cancellationToken).ConfigureAwait(false);
        encoder.SetSoftwareBitmap(pixels);
        var scale = (double)size / Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        if (scale < 1)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale);
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
        var bytes = new byte[output.Size];
        output.Seek(0);
        using var stream = output.AsStreamForRead();
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    public async Task<FileTransferResult> DownloadAsync(IReadOnlyList<MediaItem> items, string localFolder, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentException.ThrowIfNullOrEmpty(localFolder);
        var total = items.Sum(i => i.Size);
        long done = 0;
        var count = 0;
        string? first = null;
        foreach (var item in items)
        {
            if (!_files.TryGetValue(item.Id, out var file))
            {
                throw new FileNotFoundException("The file is no longer listed; refresh the page.", item.Name);
            }

            var name = RemoteFiles.UniqueName(RemoteFiles.ToWindowsName(item.Name), isDirectory: false, n => File.Exists(Path.Combine(localFolder, n)));
            var local = Path.Combine(localFolder, name);
            first ??= local;
            var before = done;
            try
            {
                await using var source = await file.OpenStreamForReadAsync().ConfigureAwait(false);
                await using var target = File.Create(local);
                done = await CopyAsync(source, target, before, total, item.Name, progress, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                File.Delete(local);
                throw;
            }

            count++;
        }

        return new FileTransferResult(count, done, first ?? localFolder);
    }

    public async Task<FileTransferResult> UploadAsync(IReadOnlyList<string> localFiles, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(localFiles);
        var root = StorageDevice.FromId(device.Id);
        var storages = await root.GetFoldersAsync().AsTask(cancellationToken).ConfigureAwait(false);
        if (storages.Count == 0)
        {
            throw new MediaSourceLockedException();
        }

        // Same album as over adb: Pictures/DroidDevice Studio on the internal storage (listed first).
        var pictures = await storages[0].CreateFolderAsync("Pictures", CreationCollisionOption.OpenIfExists).AsTask(cancellationToken).ConfigureAwait(false);
        var album = await pictures.CreateFolderAsync(RemoteFiles.NameOf(MediaService.ImportFolder), CreationCollisionOption.OpenIfExists).AsTask(cancellationToken).ConfigureAwait(false);
        var total = localFiles.Sum(f => new FileInfo(f).Length);
        long done = 0;
        var count = 0;
        foreach (var local in localFiles)
        {
            var name = Path.GetFileName(local);
            var file = await album.CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName).AsTask(cancellationToken).ConfigureAwait(false);
            try
            {
                await using var source = File.OpenRead(local);
                await using var target = await file.OpenStreamForWriteAsync().ConfigureAwait(false);
                done = await CopyAsync(source, target, done, total, name, progress, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // A half file on the phone would show up as a broken photo.
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete).AsTask(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            count++;
        }

        return new FileTransferResult(count, done, MediaService.ImportFolder);
    }

    private static async Task<long> CopyAsync(Stream source, Stream target, long done, long total, string name, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 << 20];
        int read;
        progress?.Report(new FileTransferProgress(done, total, name));
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            done += read;
            progress?.Report(new FileTransferProgress(done, total, name));
        }

        return done;
    }

    public async Task DeleteAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            if (_files.TryRemove(item.Id, out var file))
            {
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete).AsTask(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public Task<IReadOnlyList<MediaItem>> TrashAsync(IReadOnlyList<MediaItem> items, bool trashed, CancellationToken cancellationToken)
        => throw new NotSupportedException("MTP has no trash.");
}
