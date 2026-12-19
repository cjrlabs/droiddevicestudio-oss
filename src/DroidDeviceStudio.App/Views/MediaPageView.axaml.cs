using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;
using DroidDeviceStudio.Core.Media;

namespace DroidDeviceStudio.App.Views;

public sealed partial class MediaPageView : UserControl
{
    /// <summary>Tile width plus spacing (Border.tile and the row StackPanel).</summary>
    private const double TileStep = 128 + 8;

    public MediaPageView()
    {
        InitializeComponent();
        DropTarget.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        DropTarget.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        DropTarget.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        DropTarget.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private MediaPageViewModel? Page => DataContext as MediaPageViewModel;

    // ---- Grid ----

    private void OnGridSizeChanged(object? sender, SizeChangedEventArgs e)
        => Page?.SetColumns((int)Math.Floor((e.NewSize.Width - 16 + 8) / TileStep));

    private void OnRowPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (Page is { } page && e.Index >= 0 && e.Index < page.Rows.Count)
        {
            page.Realize(page.Rows[e.Index]);
        }
    }

    private void OnRowClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (e.Container.DataContext is MediaRowViewModel row)
        {
            MediaPageViewModel.Release(row);
        }
    }

    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (Page is not { } page || (sender as Control)?.DataContext is not MediaTileViewModel tile
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;
        RowList.Focus();
        var modifiers = e.KeyModifiers;
        if (e.ClickCount == 2 && modifiers == KeyModifiers.None)
        {
            OpenViewer(page, tile);
            return;
        }

        page.Click(tile, modifiers.HasFlag(KeyModifiers.Control), modifiers.HasFlag(KeyModifiers.Shift));
    }

    // ---- Full-screen view ----

    private void OpenViewer(MediaPageViewModel page, MediaTileViewModel? tile)
    {
        page.OpenViewerCommand.Execute(tile);
        Viewer.Focus();
    }

    private void OnViewerKeyDown(object? sender, KeyEventArgs e)
    {
        if (Page is not { } page)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                page.CloseViewerCommand.Execute(null);
                RowList.Focus();
                break;
            case Key.Right or Key.PageDown or Key.Space:
                page.ViewerNextCommand.Execute(null);
                break;
            case Key.Left or Key.PageUp or Key.Back:
                page.ViewerPreviousCommand.Execute(null);
                break;
            case Key.Enter:
                page.OpenOriginalCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnViewerImageDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Page is { } page)
        {
            page.CloseViewerCommand.Execute(null);
            RowList.Focus();
        }
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (Page is not { } page)
        {
            return;
        }

        if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            page.SelectAllCommand.Execute(null);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            page.SelectNoneCommand.Execute(null);
        }
        else if (e.Key == Key.Enter && page.HasSingleSelection)
        {
            e.Handled = true;
            OpenViewer(page, null);
        }
        else if (e.Key == Key.Delete && page is { HasSelection: true, CanAct: true })
        {
            e.Handled = true;
            page.AskDeleteCommand.Execute(null);
        }
    }

    // ---- Copying ----

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepts = Page is { IsAvailable: true, CanAct: true } && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.IsVisible = accepts;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => DropOverlay.IsVisible = false;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        if (Page is not { } page || e.DataTransfer.TryGetFiles() is not { } items)
        {
            return;
        }

        e.Handled = true;
        await page.UploadAsync([.. items.Select(i => i.TryGetLocalPath()).OfType<string>()]).ConfigureAwait(true);
    }

    private async void OnUploadClick(object? sender, RoutedEventArgs e)
    {
        if (Page is not { } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var start = await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Pictures).ConfigureAwait(true);
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.MediaUploadPickerTitle,
            AllowMultiple = true,
            SuggestedStartLocation = start,
            FileTypeFilter =
            [
                new FilePickerFileType(Strings.MediaUploadFileType)
                {
                    Patterns = ["*.jpg", "*.jpeg", "*.png", "*.gif", "*.webp", "*.heic", "*.heif", "*.avif", "*.bmp", "*.dng",
                        "*.mp4", "*.mov", "*.m4v", "*.3gp", "*.mkv", "*.webm", "*.avi"],
                },
            ],
        }).ConfigureAwait(true);
        var files = picked.Select(f => f.TryGetLocalPath()).OfType<string>().Where(MediaParsers.IsMediaFile).ToList();
        await page.UploadAsync(files).ConfigureAwait(true);
    }

    private async void OnDownloadClick(object? sender, RoutedEventArgs e)
    {
        if (Page is not { HasSelection: true } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        var start = await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Pictures).ConfigureAwait(true);
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.FilesDownloadPickerTitle,
            SuggestedStartLocation = start,
        }).ConfigureAwait(true);
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } folder)
        {
            await page.DownloadAsync(folder).ConfigureAwait(true);
        }
    }
}
