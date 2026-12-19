using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Media;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

public enum MediaFilter
{
    All,
    Images,
    Videos,
}

/// <summary>
/// The device's photos and videos as a grid grouped by month, with album and type filter, preview and copy/delete.
/// The grid is a virtualized list of rows (month headers and rows of tiles): thumbnails are fetched and decoded only
/// for rows on screen and released when they scroll away, so large libraries stay light.
/// </summary>
public sealed partial class MediaPageViewModel : PageViewModel, IDisposable
{
    /// <summary>Thumbnail pixels: tiles are 128 px, sharp at 200 % scaling.</summary>
    private const int ThumbnailSize = 256;

    private const int PreviewSize = 512;
    private const int ThumbnailBatch = 40;

    private readonly IMediaService _media;
    private readonly ICompanionService _companion;
    private readonly IMtpDevices _mtp;
    private readonly ICommandLog _log;
    private IReadOnlyList<MediaItem> _all = [];
    private List<MediaTileViewModel> _filtered = [];
    private readonly HashSet<long> _selected = [];
    private int _anchor = -1;
    private int _columns = 6;
    private string? _serial;
    private string? _loadedSerial;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _transferCancel;
    private DeviceItemViewModel? _watched;

    // Thumbnails: JPEG bytes stay cached (about 10 KB each), decoded bitmaps only while their row is on screen.
    private readonly Dictionary<long, byte[]> _jpegs = [];
    private readonly HashSet<long> _noThumbnail = [];
    private readonly List<MediaTileViewModel> _queue = [];
    private bool _fetching;
    private CancellationTokenSource _thumbnails = new();

    public MediaPageViewModel(DevicesViewModel devices, IMediaService media, ICompanionService companion, IMtpDevices mtp, ICommandLog log)
    {
        Devices = devices;
        _media = media;
        _companion = companion;
        _mtp = mtp;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
        mtp.Changed += OnMtpChanged;

        // Originals opened on the PC last time.
        CleanViewerTemp();
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability ----

    /// <summary>
    /// adb when a device with USB debugging is ready (MediaStore, trash, companion pictures); otherwise a phone
    /// connected for "File transfer" (MTP).
    /// </summary>
    private IMediaSource? Source
    {
        get
        {
            if (Device is { IsOk: true } device && device.Feature(Features.MediaBrowse).IsEnabled)
            {
                return new AdbMediaSource(device.Serial, device.Feature(Features.MediaThumbnails).IsEnabled,
                    device.Feature(Features.MediaTrash).IsEnabled, _media, _companion);
            }

            return _mtp.Devices is [var first, ..] ? _mtp.Open(first) : null;
        }
    }

    public string? UnavailableText => Source is not null
        ? null
        : Device?.Feature(Features.MediaBrowse) is { IsEnabled: false, Reason: { } reason } ? reason : Strings.MediaNeedDevice;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    private bool CanThumbnail => Source?.HasPictures == true;

    /// <summary>Shown above the grid while the page works over MTP: what works and what doesn't.</summary>
    public string? MtpText => Source?.MtpName is { } name ? string.Format(CultureInfo.CurrentCulture, Formats.MediaMtpConnected, name) : null;

    public bool IsMtp => MtpText is not null;

    public bool ShowNoThumbnailsHint => IsLoaded && !CanThumbnail;

    // ---- Filter ----

    public ObservableCollection<AlbumItemViewModel> Albums { get; } = [];

    [ObservableProperty]
    public partial AlbumItemViewModel? SelectedAlbum { get; set; }

    public IReadOnlyList<MediaFilterItem> Filters { get; } =
    [
        new(MediaFilter.All, Strings.MediaKindAll),
        new(MediaFilter.Images, Strings.MediaKindImages),
        new(MediaFilter.Videos, Strings.MediaKindVideos),
    ];

    [ObservableProperty]
    public partial MediaFilterItem? SelectedFilter { get; set; }

    // ---- Grid ----

    /// <summary>Month headers and rows of tiles, for the virtualized list.</summary>
    public ObservableCollection<MediaRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGrid), nameof(ShowEmpty), nameof(CanAct))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowGrid), nameof(ShowEmpty))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsLoaded => _loadedSerial is not null;

    public bool ShowGrid => IsLoaded && !HasError && _filtered.Count > 0;

    public bool ShowEmpty => IsLoaded && !IsLoading && !HasError && _filtered.Count == 0;

    public string EmptyText => _all.Count == 0 ? Strings.MediaEmpty : Strings.MediaNoMatch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnailError))]
    public partial UserError? ThumbnailError { get; private set; }

    public bool HasThumbnailError => ThumbnailError is not null;

    public string CountText => _selected.Count > 0
        ? string.Format(CultureInfo.CurrentCulture, Formats.MediaSelected, _selected.Count, Formats.Bytes(SelectedItems.Sum(i => i.Size)))
        : string.Format(CultureInfo.CurrentCulture, Formats.MediaCount, _filtered.Count(t => t.Item.Kind == MediaKind.Image), _filtered.Count(t => t.Item.Kind == MediaKind.Video));

    /// <summary>The view reports how many tiles fit in a row.</summary>
    public void SetColumns(int columns)
    {
        columns = Math.Max(1, columns);
        if (columns != _columns)
        {
            _columns = columns;
            BuildRows();
        }
    }

    // ---- Selection ----

    private IEnumerable<MediaItem> SelectedItems => _filtered.Where(t => t.IsSelected).Select(t => t.Item);

    public bool HasSelection => _selected.Count > 0;

    public bool HasSingleSelection => _selected.Count == 1;

    /// <summary>The selected item when exactly one is selected.</summary>
    public MediaTileViewModel? Current => _selected.Count == 1 ? _filtered.FirstOrDefault(t => t.IsSelected) : null;

    [ObservableProperty]
    public partial Bitmap? Preview { get; private set; }

    private CancellationTokenSource? _preview;

    /// <summary>Click: only this one. Ctrl: toggle. Shift: range from the last click (like Explorer).</summary>
    public void Click(MediaTileViewModel tile, bool toggle, bool range)
    {
        ArgumentNullException.ThrowIfNull(tile);
        var index = _filtered.IndexOf(tile);
        if (index < 0)
        {
            return;
        }

        if (range && _anchor >= 0 && _anchor < _filtered.Count)
        {
            if (!toggle)
            {
                ClearSelectionCore();
            }

            var (from, to) = _anchor <= index ? (_anchor, index) : (index, _anchor);
            for (var i = from; i <= to; i++)
            {
                SetSelected(_filtered[i], true);
            }
        }
        else if (toggle)
        {
            SetSelected(tile, !tile.IsSelected);
            _anchor = index;
        }
        else
        {
            ClearSelectionCore();
            SetSelected(tile, true);
            _anchor = index;
        }

        SelectionChanged();
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var tile in _filtered)
        {
            SetSelected(tile, true);
        }

        SelectionChanged();
    }

    [RelayCommand]
    private void SelectNone()
    {
        ClearSelectionCore();
        _anchor = -1;
        SelectionChanged();
    }

    private void SetSelected(MediaTileViewModel tile, bool selected)
    {
        tile.IsSelected = selected;
        if (selected)
        {
            _selected.Add(tile.Item.Id);
        }
        else
        {
            _selected.Remove(tile.Item.Id);
        }
    }

    private void ClearSelectionCore()
    {
        foreach (var tile in _filtered.Where(t => t.IsSelected))
        {
            tile.IsSelected = false;
        }

        _selected.Clear();
    }

    private void SelectionChanged()
    {
        IsConfirmingDelete = false;
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasSingleSelection));
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowSelectHint));
        _ = LoadPreviewAsync();
    }

    public bool ShowSelectHint => ShowGrid && !HasSelection;

    /// <summary>A sharper picture of the one selected item (512 px from the companion).</summary>
    private async Task LoadPreviewAsync()
    {
        _preview?.Cancel();
        _preview?.Dispose();
        _preview = null;
        var old = Preview;
        Preview = null;
        old?.Dispose();
        if (Current is not { } tile || Source is not { } source || !CanThumbnail)
        {
            return;
        }

        var cancel = new CancellationTokenSource();
        _preview = cancel;
        try
        {
            var result = await source.GetPicturesAsync(tile.Item.Kind, [tile.Item.Id], PreviewSize, cancel.Token).ConfigureAwait(true);
            if (result.TryGetValue(tile.Item.Id, out var jpeg) && !cancel.IsCancellationRequested)
            {
                var bitmap = await Task.Run(() => Decode(jpeg), cancel.Token).ConfigureAwait(true);
                if (cancel.IsCancellationRequested || Current != tile)
                {
                    bitmap?.Dispose();
                    return;
                }

                Preview = bitmap;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // The tile picture stays; a missing big preview isn't worth an error.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    // ---- Copy and delete ----

    public bool CanAct => IsLoaded && !IsLoading && !IsTransferring && !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; private set; }

    public string DeleteText
    {
        get
        {
            var what = _selected.Count == 1 && Current is { } one
                ? string.Format(CultureInfo.CurrentCulture, Formats.MediaOneItem, one.Item.Name)
                : string.Format(CultureInfo.CurrentCulture, Formats.MediaManyItems, _selected.Count);
            return string.Format(CultureInfo.CurrentCulture, CanTrash ? Formats.MediaConfirmTrash : Formats.MediaConfirmDelete, what);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    [NotifyPropertyChangedFor(nameof(CanUndoTrash))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    public partial UserError? ActionError { get; private set; }

    public bool HasActionError => ActionError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowDownloaded))]
    public partial string? DownloadedPath { get; private set; }

    public bool CanShowDownloaded => DownloadedPath is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsTransferring { get; private set; }

    [ObservableProperty]
    public partial string? TransferText { get; private set; }

    [ObservableProperty]
    public partial string? TransferAmount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferValue), nameof(IsTransferIndeterminate))]
    public partial double? TransferPercent { get; private set; }

    public double TransferValue => TransferPercent ?? 0;

    public bool IsTransferIndeterminate => TransferPercent is null;

    [RelayCommand]
    private void CancelTransfer() => _transferCancel?.Cancel();

    [RelayCommand]
    private void ShowDownloaded()
    {
        if (DownloadedPath is { } path)
        {
            UrlLauncher.ShowInFolder(path);
        }
    }

    [RelayCommand]
    private void AskDelete()
    {
        if (HasSelection && CanAct)
        {
            ClearMessages();
            OnPropertyChanged(nameof(DeleteText));
            IsConfirmingDelete = true;
        }
    }

    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;

    /// <summary>Android 11+: "Delete" moves into the trash; "Delete permanently" stays as the second choice.</summary>
    public bool CanTrash => Source?.HasTrash == true;

    public bool CannotTrash => !CanTrash;

    /// <summary>"Delete": into the trash where Android has one, otherwise permanently.</summary>
    [RelayCommand]
    private Task ConfirmDeleteAsync() => DeleteCoreAsync(permanent: !CanTrash);

    [RelayCommand]
    private Task ConfirmDeletePermanentlyAsync() => DeleteCoreAsync(permanent: true);

    private async Task DeleteCoreAsync(bool permanent)
    {
        if (Source is not { } source || !CanAct || !HasSelection)
        {
            return;
        }

        var items = SelectedItems.ToList();
        var what = items is [var one]
            ? string.Format(CultureInfo.CurrentCulture, Formats.MediaOneItem, one.Name)
            : string.Format(CultureInfo.CurrentCulture, Formats.MediaManyItems, items.Count);
        IsConfirmingDelete = false;
        IsBusy = true;
        LastTrashed = null;
        try
        {
            if (permanent)
            {
                await source.DeleteAsync(items, CancellationToken.None).ConfigureAwait(true);
                Message = string.Format(CultureInfo.CurrentCulture, Formats.MediaDeleted, what);
            }
            else
            {
                var refused = await source.TrashAsync(items, trashed: true, CancellationToken.None).ConfigureAwait(true);
                var moved = items.Except(refused).ToList();
                Message = refused.Count == 0
                    ? string.Format(CultureInfo.CurrentCulture, Formats.MediaTrashed, what)
                    : string.Format(CultureInfo.CurrentCulture, Formats.MediaTrashedPartly, moved.Count, refused.Count);
                LastTrashed = moved;
            }

            ClearSelectionCore();
            SelectionChanged();
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ActionError = UserError.From(Strings.FilesDeleteFailed, ex, CommandsText);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>What the last "Delete" put into the trash, for "Undo" right after.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndoTrash))]
    public partial IReadOnlyList<MediaItem>? LastTrashed { get; private set; }

    public bool CanUndoTrash => LastTrashed is { Count: > 0 } && HasMessage;

    [RelayCommand]
    private async Task UndoTrashAsync()
    {
        if (Source is not { HasTrash: true } source || LastTrashed is not { Count: > 0 } items || !CanAct)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var refused = await source.TrashAsync(items, trashed: false, CancellationToken.None).ConfigureAwait(true);
            LastTrashed = null;
            Message = refused.Count == 0 ? Strings.MediaRestored : string.Format(CultureInfo.CurrentCulture, Formats.MediaRestoredPartly, refused.Count);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ActionError = UserError.From(Strings.MediaRestoreFailed, ex, CommandsText);
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Copies the selection into <paramref name="localFolder"/>.</summary>
    public async Task DownloadAsync(string localFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(localFolder);
        if (Source is not { } source || !CanAct || !HasSelection)
        {
            return;
        }

        var items = SelectedItems.ToList();
        await TransferAsync(upload: false, async (progress, token) =>
        {
            var result = await source.DownloadAsync(items, localFolder, progress, token).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, Formats.FilesDownloaded, result.Files, Formats.Bytes(result.Bytes));
            DownloadedPath = result.Target;
        }, Strings.FilesDownloadFailed).ConfigureAwait(true);
    }

    /// <summary>Copies picked or dropped photos and videos to the device (album "DroidDevice Studio").</summary>
    public async Task UploadAsync(IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (Source is not { } source || !CanAct || files.Count == 0)
        {
            return;
        }

        ClearMessages();
        if (files.FirstOrDefault(f => Directory.Exists(f) || !MediaParsers.IsMediaFile(f)) is { } other)
        {
            ActionError = UserError.Plain(string.Format(CultureInfo.CurrentCulture, Formats.MediaNotMedia, Path.GetFileName(other.TrimEnd(Path.DirectorySeparatorChar))));
            return;
        }

        await TransferAsync(upload: true, async (progress, token) =>
        {
            var result = await source.UploadAsync(files, progress, token).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, Formats.FilesUploaded, result.Files, Formats.Bytes(result.Bytes)) + " " + Strings.MediaUploadHint;
        }, Strings.FilesUploadFailed).ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task TransferAsync(bool upload, Func<IProgress<FileTransferProgress>, CancellationToken, Task> work, string failed)
    {
        using var cancel = new CancellationTokenSource();
        _transferCancel = cancel;
        ClearMessages();
        IsConfirmingDelete = false;
        IsTransferring = true;
        TransferText = Strings.FilesTransferPreparing;
        TransferAmount = null;
        TransferPercent = null;
        var lastUpdate = DateTime.MinValue;
        var progress = new Progress<FileTransferProgress>(p =>
        {
            var now = DateTime.UtcNow;
            if (!IsTransferring || ((now - lastUpdate).TotalMilliseconds < 100 && p.Done < p.Total))
            {
                return;
            }

            lastUpdate = now;
            if (p.CurrentName.Length > 0)
            {
                TransferText = string.Format(CultureInfo.CurrentCulture, upload ? Formats.FilesTransferUploading : Formats.FilesTransferDownloading, p.CurrentName);
            }

            TransferAmount = string.Format(CultureInfo.CurrentCulture, Formats.FilesTransferAmount, Formats.Bytes(p.Done), Formats.Bytes(p.Total));
            TransferPercent = p.Fraction * 100;
        });

        try
        {
            await work(progress, cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ActionError = UserError.From(failed, ex, CommandsText);
        }
        finally
        {
            _transferCancel = null;
            IsTransferring = false;
            TransferPercent = null;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    private void ClearMessages()
    {
        Message = null;
        ActionError = null;
        DownloadedPath = null;
        LastTrashed = null;
    }

    public string CommandsText => Source?.Serial is { } serial ? CommandLogText.Format(_log.GetEntries(serial), 40) : "";

    // ---- Thumbnails: requested by the view for rows on screen ----

    /// <summary>A row came on screen: decode cached thumbnails, queue the missing ones.</summary>
    public void Realize(MediaRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        foreach (var tile in row.Tiles)
        {
            tile.IsRealized = true;
            if (tile.Thumbnail is not null || _noThumbnail.Contains(tile.Item.Id))
            {
                continue;
            }

            if (_jpegs.TryGetValue(tile.Item.Id, out var jpeg))
            {
                _ = DecodeIntoAsync(tile, jpeg);
            }
            else if (CanThumbnail && !_queue.Contains(tile))
            {
                _queue.Add(tile);
            }
        }

        _ = FetchThumbnailsAsync();
    }

    /// <summary>A row left the screen: give its bitmaps back.</summary>
    public static void Release(MediaRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        foreach (var tile in row.Tiles)
        {
            tile.IsRealized = false;
            var bitmap = tile.Thumbnail;
            tile.Thumbnail = null;
            bitmap?.Dispose();
        }
    }

    private async Task FetchThumbnailsAsync()
    {
        if (_fetching || Source is not { } source)
        {
            return;
        }

        _fetching = true;
        var token = _thumbnails.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Rows that scrolled away before their turn are skipped.
                _queue.RemoveAll(t => !t.IsRealized);
                if (_queue.Count == 0)
                {
                    break;
                }

                var kind = _queue[0].Item.Kind;
                var batch = _queue.Where(t => t.Item.Kind == kind).Take(ThumbnailBatch).ToList();
                _queue.RemoveAll(batch.Contains);
                var result = await source.GetPicturesAsync(kind, [.. batch.Select(t => t.Item.Id)], ThumbnailSize, token).ConfigureAwait(true);
                foreach (var tile in batch)
                {
                    if (result.TryGetValue(tile.Item.Id, out var jpeg))
                    {
                        _jpegs[tile.Item.Id] = jpeg;
                        if (tile.IsRealized)
                        {
                            _ = DecodeIntoAsync(tile, jpeg);
                        }
                    }
                    else
                    {
                        _noThumbnail.Add(tile.Item.Id);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown once above the grid; the grid itself keeps working.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _queue.Clear();
            ThumbnailError = UserError.From(Strings.MediaThumbnailsFailed, ex, CommandsText);
        }
        finally
        {
            _fetching = false;
        }
    }

    private static async Task DecodeIntoAsync(MediaTileViewModel tile, byte[] jpeg)
    {
        var bitmap = await Task.Run(() => Decode(jpeg)).ConfigureAwait(true);
        if (tile.IsRealized && tile.Thumbnail is null)
        {
            tile.Thumbnail = bitmap;
        }
        else
        {
            bitmap?.Dispose();
        }
    }

    private static Bitmap? Decode(byte[] jpeg)
    {
        try
        {
            using var stream = new MemoryStream(jpeg);
            return new Bitmap(stream);
        }
#pragma warning disable CA1031 // A broken thumbnail just stays empty.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    // ---- Loading ----

    public override void OnNavigatedTo() => Sync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (Source is not { } source || IsUnavailable)
        {
            return;
        }

        _load?.Cancel();
        var load = new CancellationTokenSource();
        _load = load;
        IsLoading = true;
        Error = null;
        try
        {
            _all = await source.ListAsync(load.Token).ConfigureAwait(true);
            _loadedSerial = source.Key;
            BuildAlbums();
            ApplyFilter();
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _loadedSerial = source.Key;
            _all = [];
            ApplyFilter();
            Error = ex is MediaSourceLockedException
                ? UserError.Plain(Strings.MediaMtpLocked)
                : UserError.From(Strings.MediaLoadFailed, ex, CommandsText);
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
                _load = null;
            }

            load.Dispose();
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(ShowGrid));
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(ShowNoThumbnailsHint));
            OnPropertyChanged(nameof(CanAct));
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    private bool _buildingAlbums;

    private void BuildAlbums()
    {
        var keep = SelectedAlbum?.Name;
        _buildingAlbums = true;
        Albums.Clear();
        Albums.Add(new AlbumItemViewModel(null, Strings.MediaAllAlbums, _all.Count));
        foreach (var group in _all.GroupBy(i => i.Album, StringComparer.Ordinal).OrderByDescending(g => g.Count()))
        {
            Albums.Add(new AlbumItemViewModel(group.Key, group.Key.Length > 0 ? group.Key : Strings.MediaAlbumNone, group.Count()));
        }

        SelectedAlbum = Albums.FirstOrDefault(a => a.Album is not null && a.Album == keep) ?? Albums[0];
        SelectedFilter ??= Filters[0];
        _buildingAlbums = false;
    }

    partial void OnSelectedAlbumChanged(AlbumItemViewModel? value)
    {
        if (!_buildingAlbums)
        {
            ApplyFilter();
        }
    }

    partial void OnSelectedFilterChanged(MediaFilterItem? value)
    {
        if (!_buildingAlbums)
        {
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        // New tiles: the viewer's item is gone from the list (refresh, other album, after deleting).
        CloseViewer();
        var album = SelectedAlbum?.Album;
        var filter = SelectedFilter?.Filter ?? MediaFilter.All;
        _filtered = [.. _all
            .Where(i => album is null || i.Album == album)
            .Where(i => filter == MediaFilter.All || (filter == MediaFilter.Images) == (i.Kind == MediaKind.Image))
            .Select(i => new MediaTileViewModel(i) { IsSelected = _selected.Contains(i.Id) })];

        // Selection only covers what is visible: hidden items must not be deleted by surprise.
        _selected.IntersectWith(_filtered.Select(t => t.Item.Id));
        _anchor = -1;
        _queue.Clear();
        BuildRows();
        SelectionChanged();
        OnPropertyChanged(nameof(ShowGrid));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void BuildRows()
    {
        foreach (var row in Rows)
        {
            Release(row);
        }

        Rows.Clear();
        foreach (var month in _filtered.GroupBy(t => (t.Item.Date.ToLocalTime().Year, t.Item.Date.ToLocalTime().Month)))
        {
            var first = month.First().Item.Date.ToLocalTime();
            Rows.Add(new MediaRowViewModel(first.ToString("MMMM yyyy", CultureInfo.CurrentCulture), []));
            foreach (var chunk in month.Chunk(_columns))
            {
                Rows.Add(new MediaRowViewModel(null, chunk));
            }
        }
    }

    // ---- Following the selected device ----

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Sync();
        }
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            Sync();
        }
    }

    private void Sync()
    {
        if (_watched != Device)
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnDeviceChanged;
            }

            _watched = Device;
            if (_watched is not null)
            {
                _watched.PropertyChanged += OnDeviceChanged;
            }
        }

        if (Source?.Key != _serial)
        {
            _serial = Source?.Key;
            _load?.Cancel();
            _load = null;
            IsLoading = false;
            _transferCancel?.Cancel();
            _thumbnails.Cancel();
            _thumbnails.Dispose();
            _thumbnails = new CancellationTokenSource();
            _loadedSerial = null;
            _all = [];
            _jpegs.Clear();
            _noThumbnail.Clear();
            _selected.Clear();
            ThumbnailError = null;
            Error = null;
            IsConfirmingDelete = false;
            ClearMessages();
            BuildAlbums();
            ApplyFilter();
        }

        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(ShowNoThumbnailsHint));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanTrash));
        OnPropertyChanged(nameof(CannotTrash));
        OnPropertyChanged(nameof(MtpText));
        OnPropertyChanged(nameof(IsMtp));

        if (IsAvailable && _loadedSerial is null && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>A phone connected or disconnected for "File transfer": the watcher reports on a background thread.</summary>
    private void OnMtpChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Sync);

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        _mtp.Changed -= OnMtpChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _load?.Cancel();
        _thumbnails.Cancel();
        _thumbnails.Dispose();
        _preview?.Cancel();
        _preview?.Dispose();
        foreach (var row in Rows)
        {
            Release(row);
        }

        Preview?.Dispose();
        _viewer?.Cancel();
        _viewer?.Dispose();
        ViewerImage?.Dispose();
        CleanViewerTemp();
    }
}

public sealed record MediaFilterItem(MediaFilter Filter, string Name);

/// <summary><paramref name="album"/> null = all albums.</summary>
public sealed class AlbumItemViewModel(string? album, string name, int count)
{
    public string? Album { get; } = album;

    public string Name { get; } = name;

    public string Label { get; } = string.Format(CultureInfo.CurrentCulture, Formats.MediaAlbum, name, count);
}

/// <summary>A month header (<paramref name="header"/> set) or one row of tiles.</summary>
public sealed class MediaRowViewModel(string? header, IReadOnlyList<MediaTileViewModel> tiles)
{
    public string? Header { get; } = header;

    public bool IsHeader => Header is not null;

    public IReadOnlyList<MediaTileViewModel> Tiles { get; } = tiles;
}

public sealed partial class MediaTileViewModel(MediaItem item) : ViewModelBase
{
    public MediaItem Item { get; } = item;

    /// <summary>On screen right now (its row is realized).</summary>
    internal bool IsRealized { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    public partial Bitmap? Thumbnail { get; set; }

    public bool HasThumbnail => Thumbnail is not null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public bool IsVideo => Item.Kind == MediaKind.Video;

    public string DurationText => Item.Duration is { } d ? (d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : d.ToString(@"m\:ss", CultureInfo.InvariantCulture)) : "";

    public string DateText => Item.Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string SizeText => Formats.Bytes(Item.Size);

    public bool HasDimensions => Item.Width > 0 && Item.Height > 0;

    public string DimensionsText => string.Format(CultureInfo.CurrentCulture, Formats.MediaDimensions, Item.Width, Item.Height);

    public bool HasDuration => Item.Duration is not null;

    public string AlbumText => Item.Album.Length > 0 ? Item.Album : Strings.MediaAlbumNone;
}
