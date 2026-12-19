using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;
using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.App.Views;

public sealed partial class AppsPageView : UserControl
{
    public AppsPageView()
    {
        InitializeComponent();
        DropTarget.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        DropTarget.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        DropTarget.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        DropTarget.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private AppsPageViewModel? Page => DataContext as AppsPageViewModel;

    /// <summary>Only files, and only while installing is possible; anything else shows the "no" cursor.</summary>
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepts = Page is { CanInstall: true, CanAct: true } && e.DataTransfer.Contains(DataFormat.File);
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
        var files = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
        await page.InstallAsync(files).ConfigureAwait(true);
    }

    private async void OnInstallClick(object? sender, RoutedEventArgs e)
    {
        if (Page is not { } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.AppsInstallPickerTitle,
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(Strings.AppsInstallFileType) { Patterns = [.. ApkFiles.Extensions.Select(x => "*." + x)] }],
        }).ConfigureAwait(true);

        var files = picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        await page.InstallAsync(files).ConfigureAwait(true);
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (Page is not { CanExport: true } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var extension = page.ExportsBundle ? "apks" : "apk";
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.AppExportTitle,
            SuggestedFileName = page.SuggestedExportName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(page.ExportsBundle ? Strings.AppExportFileTypeApks : Strings.AppExportFileTypeApk) { Patterns = ["*." + extension] }],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is { } path)
        {
            await page.ExportAsync(path).ConfigureAwait(true);
        }
    }
}
