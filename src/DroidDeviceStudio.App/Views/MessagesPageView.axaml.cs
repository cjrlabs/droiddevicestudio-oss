using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;

namespace DroidDeviceStudio.App.Views;

public sealed partial class MessagesPageView : UserControl
{
    private static readonly FilePickerFileType XmlType = new(Strings.MessagesXmlFileType) { Patterns = ["*.xml"] };
    private static readonly FilePickerFileType TextType = new(Strings.MessagesTextFileType) { Patterns = ["*.txt"] };
    private MessagesPageViewModel? _page;

    public MessagesPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_page is not null)
        {
            _page.PropertyChanged -= OnPageChanged;
        }

        _page = DataContext as MessagesPageViewModel;
        if (_page is not null)
        {
            _page.PropertyChanged += OnPageChanged;
        }

        base.OnDataContextChanged(e);
    }

    /// <summary>A conversation opens at its newest message, like in a messenger.</summary>
    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessagesPageViewModel.CurrentConversation))
        {
            Dispatcher.UIThread.Post(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Background);
        }
    }

    private async void OnBackupClick(object? sender, RoutedEventArgs e)
        => await SaveAsync(text: false).ConfigureAwait(true);

    private async void OnSaveTextClick(object? sender, RoutedEventArgs e)
        => await SaveAsync(text: true).ConfigureAwait(true);

    private async void OnSaveAttachmentClick(object? sender, RoutedEventArgs e)
    {
        if (_page is not { } page || (sender as Control)?.DataContext is not AttachmentViewModel attachment
            || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.MessagesSaveAttachment,
            SuggestedFileName = attachment.Name,
            DefaultExtension = attachment.Extension,
            FileTypeChoices = [new FilePickerFileType(Strings.MessagesAttachment) { Patterns = ["*." + attachment.Extension] }],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is { } path)
        {
            await page.SaveAttachmentAsync(attachment, path).ConfigureAwait(true);
        }
    }

    private async Task SaveAsync(bool text)
    {
        if (_page is not { } page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var calls = page.SelectedTab == 1;
        var kind = (calls, text) switch
        {
            (false, false) => MessagesBackup.SmsXml,
            (false, true) => MessagesBackup.SmsText,
            (true, false) => MessagesBackup.CallsXml,
            _ => MessagesBackup.CallsText,
        };

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = text ? Strings.MessagesSaveText : Strings.MessagesBackup,
            SuggestedFileName = page.SuggestedFileName(calls),
            DefaultExtension = text ? "txt" : "xml",
            FileTypeChoices = [text ? TextType : XmlType],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is { } path)
        {
            await page.ExportAsync(path, kind).ConfigureAwait(true);
        }
    }
}
