using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class BackupBrowserView : UserControl
{
    public BackupBrowserView()
    {
        InitializeComponent();
    }

    private BackupBrowserViewModel? Browser => DataContext as BackupBrowserViewModel;

    private void OnEntrySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Browser is { } browser && EntryList.SelectedItems is { } selected)
        {
            browser.SetSelection([.. selected.OfType<BrowserEntryViewModel>()]);
        }
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Browser is { } browser && EntryList.SelectedItem is BrowserEntryViewModel entry && e.Source is Visual source
            && source.FindAncestorOfType<ListBoxItem>() is not null)
        {
            browser.OpenEntry(entry);
        }
    }

    private void OnEntryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Browser is { } browser && EntryList.SelectedItems is { Count: 1 } && EntryList.SelectedItem is BrowserEntryViewModel entry)
        {
            browser.OpenEntry(entry);
            e.Handled = true;
        }
    }

    private async void OnCopyToClick(object? sender, RoutedEventArgs e)
    {
        if (Browser is not { HasSelection: true } browser || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Strings.BrowserCopyPick, AllowMultiple = false }).ConfigureAwait(true);
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            await browser.CopyToAsync(path).ConfigureAwait(true);
        }
    }
}
