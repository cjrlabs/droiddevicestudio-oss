using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class ContactsPageView : UserControl
{
    private static readonly FilePickerFileType VcardType = new(Strings.ContactsFileType) { Patterns = ["*.vcf"] };

    public ContactsPageView()
    {
        InitializeComponent();
    }

    private ContactsPageViewModel? Page => DataContext as ContactsPageViewModel;

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        => Page?.SetSelection(ContactList.SelectedItems?.OfType<ContactItemViewModel>() ?? []);

    private async void OnExportAllClick(object? sender, RoutedEventArgs e) => await ExportAsync(selectedOnly: false).ConfigureAwait(true);

    private async void OnExportSelectedClick(object? sender, RoutedEventArgs e) => await ExportAsync(selectedOnly: true).ConfigureAwait(true);

    private async Task ExportAsync(bool selectedOnly)
    {
        if (Page is not { } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = selectedOnly ? Strings.ContactsExportSelected : Strings.ContactsExportAll,
            SuggestedFileName = page.SuggestedFileName,
            DefaultExtension = "vcf",
            FileTypeChoices = [VcardType],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is { } path)
        {
            await page.ExportAsync(path, selectedOnly).ConfigureAwait(true);
        }
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (Page is not { } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.ContactsImport,
            AllowMultiple = false,
            FileTypeFilter = [VcardType],
        }).ConfigureAwait(true);

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            await page.ImportAsync(path).ConfigureAwait(true);
        }
    }
}
