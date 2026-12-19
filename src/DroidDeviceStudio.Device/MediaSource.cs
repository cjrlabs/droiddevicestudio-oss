using DroidDeviceStudio.Core.Media;

namespace DroidDeviceStudio.Device;

/// <summary>
/// Where "Photos &amp; videos" gets its items from: the adb shell (MediaStore, with the companion for pictures) or,
/// without USB debugging, Windows' MTP access ("File transfer" on the phone). The page only talks to this.
/// </summary>
public interface IMediaSource
{
    /// <summary>Changes when the page should start over ("adb:&lt;serial&gt;", "mtp:&lt;device id&gt;").</summary>
    string Key { get; }

    /// <summary>adb serial for the command log; null over MTP (no shell commands).</summary>
    string? Serial { get; }

    /// <summary>Over MTP: the name Windows shows for the phone.</summary>
    string? MtpName { get; }

    bool HasPictures { get; }

    /// <summary>Delete into the system trash (adb, Android 11+); otherwise deleting is permanent.</summary>
    bool HasTrash { get; }

    Task<IReadOnlyList<MediaItem>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Encoded pictures (JPEG) of at most <paramref name="size"/> pixels on the long side, by item id.</summary>
    Task<IReadOnlyDictionary<long, byte[]>> GetPicturesAsync(MediaKind kind, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken);

    Task<FileTransferResult> DownloadAsync(IReadOnlyList<MediaItem> items, string localFolder, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken);

    Task<FileTransferResult> UploadAsync(IReadOnlyList<string> localFiles, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken);

    Task DeleteAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken);

    /// <summary>Only where <see cref="HasTrash"/>: returns the items Android refused.</summary>
    Task<IReadOnlyList<MediaItem>> TrashAsync(IReadOnlyList<MediaItem> items, bool trashed, CancellationToken cancellationToken);
}

/// <summary>The phone is connected over MTP, but Android doesn't show its storage (locked, or USB set to charging only).</summary>
public sealed class MediaSourceLockedException : Exception
{
    public MediaSourceLockedException()
        : base("The phone shares no storage over MTP.")
    {
    }

    public MediaSourceLockedException(string message)
        : base(message)
    {
    }

    public MediaSourceLockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A phone Windows sees over MTP.</summary>
public sealed record MtpDevice(string Id, string Name);

/// <summary>Phones connected over MTP, kept current by a Windows device watcher.</summary>
public interface IMtpDevices
{
    IReadOnlyList<MtpDevice> Devices { get; }

    /// <summary>Raised on a background thread when a phone comes or goes.</summary>
    event EventHandler? Changed;

    /// <summary>One source per device; it keeps the id → file mapping of its last listing.</summary>
    IMediaSource Open(MtpDevice device);
}

/// <summary>The adb way: MediaStore over the shell, pictures from the companion, files through the file service.</summary>
public sealed class AdbMediaSource(string serial, bool hasPictures, bool hasTrash, IMediaService media, ICompanionService companion) : IMediaSource
{
    public string Key => "adb:" + serial;

    public string? Serial => serial;

    public string? MtpName => null;

    public bool HasPictures => hasPictures;

    public bool HasTrash => hasTrash;

    public Task<IReadOnlyList<MediaItem>> ListAsync(CancellationToken cancellationToken) => media.ListAsync(serial, cancellationToken);

    public Task<IReadOnlyDictionary<long, byte[]>> GetPicturesAsync(MediaKind kind, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken)
        => companion.GetThumbnailsAsync(serial, kind == MediaKind.Video, ids, size, cancellationToken);

    public Task<FileTransferResult> DownloadAsync(IReadOnlyList<MediaItem> items, string localFolder, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
        => media.DownloadAsync(serial, items, localFolder, progress, cancellationToken);

    public Task<FileTransferResult> UploadAsync(IReadOnlyList<string> localFiles, IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
        => media.UploadAsync(serial, localFiles, progress, cancellationToken);

    public Task DeleteAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken) => media.DeleteAsync(serial, items, cancellationToken);

    public Task<IReadOnlyList<MediaItem>> TrashAsync(IReadOnlyList<MediaItem> items, bool trashed, CancellationToken cancellationToken)
        => media.TrashAsync(serial, items, trashed, cancellationToken);
}
