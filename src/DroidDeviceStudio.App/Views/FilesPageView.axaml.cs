using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class FilesPageView : UserControl
{
    private FilesPageViewModel? _page;
    private bool _restoringSelection;

    public FilesPageView()
    {
        InitializeComponent();
        DropTarget.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        DropTarget.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        DropTarget.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        DropTarget.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_page is not null)
        {
            _page.ItemsRebuilt -= OnItemsRebuilt;
            _page.PropertyChanged -= OnPagePropertyChanged;
        }

        _page = DataContext as FilesPageViewModel;
        if (_page is not null)
        {
            _page.ItemsRebuilt += OnItemsRebuilt;
            _page.PropertyChanged += OnPagePropertyChanged;
        }

        base.OnDataContextChanged(e);
    }

    // ---- Selection: the ListBox holds it, the view model gets a copy ----

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_restoringSelection && _page is not null && FileList.SelectedItems is { } selected)
        {
            _page.SetSelection(selected.OfType<FileItemViewModel>());
        }
    }

    /// <summary>After a refresh or sort the items are new objects: select the same names again.</summary>
    private void OnItemsRebuilt(object? sender, EventArgs e)
    {
        if (_page is null || FileList.SelectedItems is not { } selected)
        {
            return;
        }

        _restoringSelection = true;
        try
        {
            selected.Clear();
            foreach (var item in _page.Items.Where(i => _page.SelectAfterRebuild.Contains(i.Name)))
            {
                selected.Add(item);
            }
        }
        finally
        {
            _restoringSelection = false;
        }

        if (_page.Items.FirstOrDefault(i => _page.SelectAfterRebuild.Contains(i.Name)) is { } first)
        {
            Dispatcher.UIThread.Post(() => FileList.ScrollIntoView(first));
        }
    }

    /// <summary>The name field gets the focus with the name selected, ready to type over (like Explorer).</summary>
    private void OnPagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilesPageViewModel.IsNaming) && _page is { IsNaming: true })
        {
            Dispatcher.UIThread.Post(() =>
            {
                NameBox.Focus();
                var text = NameBox.Text ?? "";
                var dot = text.LastIndexOf('.');
                NameBox.SelectionStart = 0;
                NameBox.SelectionEnd = _page?.Edit == FileEdit.Rename && dot > 0 ? dot : text.Length;
            });
        }
    }

    private async void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_page is not null && (e.Source as Control)?.DataContext is FileItemViewModel item)
        {
            await _page.OpenAsync(item).ConfigureAwait(true);
        }
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_page is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when FileList.SelectedItems is { Count: 1 } && FileList.SelectedItem is FileItemViewModel item:
                e.Handled = true;
                await _page.OpenAsync(item).ConfigureAwait(true);
                break;
            case Key.Back when _page.GoUpCommand.CanExecute(null):
                e.Handled = true;
                await _page.GoUpCommand.ExecuteAsync(null).ConfigureAwait(true);
                break;
            case Key.Delete when _page is { CanWrite: true, HasSelection: true }:
                e.Handled = true;
                _page.AskDeleteCommand.Execute(null);
                break;
            case Key.F2 when _page is { CanWrite: true, HasSingleSelection: true }:
                e.Handled = true;
                _page.AskRenameCommand.Execute(null);
                break;
        }
    }

    private void OnNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (_page is null)
        {
            return;
        }

        if (e.Key == Key.Enter && _page.CanConfirmName)
        {
            e.Handled = true;
            _page.ConfirmEditCommand.Execute(null);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _page.CancelEditCommand.Execute(null);
        }
    }

    // ---- Copying ----

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepts = _page is { IsAvailable: true, CanWrite: true } && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.IsVisible = accepts;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => DropOverlay.IsVisible = false;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        if (_page is null || e.DataTransfer.TryGetFiles() is not { } items)
        {
            return;
        }

        e.Handled = true;
        var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
        await _page.UploadAsync(paths).ConfigureAwait(true);
    }

    private async void OnUploadClick(object? sender, RoutedEventArgs e)
    {
        if (_page is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.FilesUploadPickerTitle,
            AllowMultiple = true,
        }).ConfigureAwait(true);
        await _page.UploadAsync([.. picked.Select(f => f.TryGetLocalPath()).OfType<string>()]).ConfigureAwait(true);
    }

    private async void OnUploadFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_page is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.FilesUploadFolderPickerTitle,
            AllowMultiple = true,
        }).ConfigureAwait(true);
        await _page.UploadAsync([.. picked.Select(f => f.TryGetLocalPath()).OfType<string>()]).ConfigureAwait(true);
    }

    private async void OnDownloadClick(object? sender, RoutedEventArgs e)
    {
        if (_page is not { CanDownload: true } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        var start = await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads).ConfigureAwait(true);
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
