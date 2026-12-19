using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class SettingsPageView : UserControl
{
    public SettingsPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SettingsPageViewModel page)
        {
            page.PickSaveFile = PickZipAsync;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is SettingsPageViewModel page && page.PickSaveFile == PickZipAsync)
        {
            page.PickSaveFile = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private async Task<string?> PickZipAsync(string suggestedName)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanSave)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.SettingsExportLogs,
            SuggestedFileName = suggestedName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType(Strings.SettingsZipFileType) { Patterns = ["*.zip"] }],
        }).ConfigureAwait(true);

        return file?.TryGetLocalPath();
    }
}
