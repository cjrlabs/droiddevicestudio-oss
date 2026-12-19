using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Media;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Full-screen view over the grid: a large picture from the companion (up to 2048 px, also for HEIC and as a still of
/// a video), arrow keys to page through the current filter, and "open on the PC" for the original (videos play there).
/// </summary>
public sealed partial class MediaPageViewModel
{
    private const int ViewerSize = 2048;

    private CancellationTokenSource? _viewer;

    /// <summary>The item shown full-screen; null while the viewer is closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewerOpen), nameof(ViewerPosition), nameof(ViewerIsVideo), nameof(ViewerOpenText))]
    [NotifyCanExecuteChangedFor(nameof(ViewerNextCommand), nameof(ViewerPreviousCommand))]
    public partial MediaTileViewModel? ViewerTile { get; private set; }

    public bool IsViewerOpen => ViewerTile is not null;

    public bool ViewerIsVideo => ViewerTile?.Item.Kind == MediaKind.Video;

    public string ViewerOpenText => ViewerIsVideo ? Strings.MediaViewerPlay : Strings.MediaViewerOpenOriginal;

    public string ViewerPosition => ViewerTile is { } tile && _filtered.IndexOf(tile) is >= 0 and var index
        ? string.Format(CultureInfo.CurrentCulture, Formats.MediaViewerPosition, index + 1, _filtered.Count)
        : "";

    /// <summary>The large picture; until it arrives the view shows the tile picture.</summary>
    [ObservableProperty]
    public partial Bitmap? ViewerImage { get; private set; }

    [ObservableProperty]
    public partial bool IsViewerLoading { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenOriginalCommand))]
    public partial bool IsOpeningOriginal { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasViewerError))]
    public partial string? ViewerError { get; private set; }

    public bool HasViewerError => ViewerError is not null;

    /// <summary>Double-click on a tile, Enter, or the "View" button: opens the viewer on that item.</summary>
    [RelayCommand]
    private void OpenViewer(MediaTileViewModel? tile)
    {
        tile ??= Current;
        if (tile is null || !_filtered.Contains(tile))
        {
            return;
        }

        Show(tile);
    }

    [RelayCommand]
    private void CloseViewer()
    {
        _viewer?.Cancel();
        ViewerTile = null;
        ViewerError = null;
        IsViewerLoading = false;
        var old = ViewerImage;
        ViewerImage = null;
        old?.Dispose();
    }

    private bool CanViewerNext() => ViewerTile is { } tile && _filtered.IndexOf(tile) is >= 0 and var i && i < _filtered.Count - 1;

    private bool CanViewerPrevious() => ViewerTile is { } tile && _filtered.IndexOf(tile) > 0;

    [RelayCommand(CanExecute = nameof(CanViewerNext))]
    private void ViewerNext() => Step(1);

    [RelayCommand(CanExecute = nameof(CanViewerPrevious))]
    private void ViewerPrevious() => Step(-1);

    private void Step(int delta)
    {
        if (ViewerTile is { } tile && _filtered.IndexOf(tile) + delta is var index && index >= 0 && index < _filtered.Count)
        {
            Show(_filtered[index]);
        }
    }

    private void Show(MediaTileViewModel tile)
    {
        // The selection follows, so the details, copying and deleting act on what is shown.
        Click(tile, toggle: false, range: false);
        ViewerError = null;
        ViewerTile = tile;
        _ = LoadViewerAsync(tile);
    }

    private async Task LoadViewerAsync(MediaTileViewModel tile)
    {
        _viewer?.Cancel();
        _viewer?.Dispose();
        var cancel = new CancellationTokenSource();
        _viewer = cancel;
        var old = ViewerImage;
        ViewerImage = null;
        old?.Dispose();
        if (Source is not { } source || !CanThumbnail)
        {
            return;
        }

        IsViewerLoading = true;
        try
        {
            var result = await source.GetPicturesAsync(tile.Item.Kind, [tile.Item.Id], ViewerSize, cancel.Token).ConfigureAwait(true);
            if (result.TryGetValue(tile.Item.Id, out var jpeg) && !cancel.IsCancellationRequested)
            {
                var bitmap = await Task.Run(() => Decode(jpeg), cancel.Token).ConfigureAwait(true);
                if (cancel.IsCancellationRequested || ViewerTile != tile)
                {
                    bitmap?.Dispose();
                    return;
                }

                ViewerImage = bitmap;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // The tile picture stays; "open on the PC" still works.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            if (_viewer == cancel)
            {
                IsViewerLoading = false;
            }
        }
    }

    private bool CanOpenOriginal() => !IsOpeningOriginal;

    /// <summary>
    /// Copies the original into a temporary folder and opens it with the Windows default program (Photos, Media
    /// Player). Only media file types: a name from the device never decides what Windows runs.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenOriginal))]
    private async Task OpenOriginalAsync()
    {
        if (ViewerTile is not { } tile || Source is not { } source)
        {
            return;
        }

        if (!MediaParsers.IsMediaFile(tile.Item.Name))
        {
            ViewerError = Strings.MediaViewerUnsupported;
            return;
        }

        IsOpeningOriginal = true;
        ViewerError = null;
        try
        {
            var folder = Path.Combine(ViewerTempRoot, tile.Item.Id.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            var local = Directory.EnumerateFiles(folder).FirstOrDefault(f => MediaParsers.IsMediaFile(f));
            if (local is null)
            {
                var result = await source.DownloadAsync([tile.Item], folder, null, CancellationToken.None).ConfigureAwait(true);
                local = result.Target;
            }

            if (MediaParsers.IsMediaFile(local) && File.Exists(local))
            {
                UrlLauncher.Open(local);
            }
            else
            {
                ViewerError = Strings.MediaViewerUnsupported;
            }
        }
#pragma warning disable CA1031 // Shown in the viewer.
        catch (Exception)
#pragma warning restore CA1031
        {
            ViewerError = Strings.MediaViewerOpenFailed;
        }
        finally
        {
            IsOpeningOriginal = false;
        }
    }

    /// <summary>Originals opened on the PC; removed when the page goes away and at the next start.</summary>
    internal static string ViewerTempRoot => Path.Combine(Path.GetTempPath(), "DroidDeviceStudio", "view");

    /// <summary>Best effort: a file still open in Photos or a player stays until next time.</summary>
    internal static void CleanViewerTemp()
    {
        try
        {
            if (Directory.Exists(ViewerTempRoot))
            {
                Directory.Delete(ViewerTempRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
