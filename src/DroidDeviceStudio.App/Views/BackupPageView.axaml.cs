using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class BackupPageView : UserControl
{
    public BackupPageView()
    {
        InitializeComponent();
    }

    private async void OnChangeFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BackupPageViewModel page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        Directory.CreateDirectory(page.BackupFolder);
        var start = await storage.TryGetFolderFromPathAsync(page.BackupFolder).ConfigureAwait(true);
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.BackupPickFolder,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        }).ConfigureAwait(true);

        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            page.SetBackupFolder(path);
        }
    }
}
