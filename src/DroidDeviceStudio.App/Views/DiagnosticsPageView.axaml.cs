using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.ViewModels;
using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.App.Views;

public sealed partial class DiagnosticsPageView : UserControl
{
    private LiveLogViewModel? _log;

    public DiagnosticsPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Unhook();
        if (DataContext is DiagnosticsPageViewModel page)
        {
            _log = page.Log;
            _log.LinesAdded += OnLinesAdded;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Unhook();
        base.OnDetachedFromVisualTree(e);
    }

    private void Unhook()
    {
        if (_log is not null)
        {
            _log.LinesAdded -= OnLinesAdded;
            _log = null;
        }
    }

    // Follow the newest line, like a terminal; pausing stops this.
    private void OnLinesAdded(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(
            () =>
            {
                if (_log is { Visible.Count: > 0 } log)
                {
                    LogList.ScrollIntoView(log.Visible.Count - 1);
                }
            },
            DispatcherPriority.Background);

    /// <summary>Ctrl+C: the selected lines as logcat printed them, in log order (not click order).</summary>
    private async void OnLogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || _log is null
            || LogList.SelectedItems is not { Count: > 0 } selected || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        var chosen = selected.OfType<LogEntry>().ToHashSet();
        var text = string.Join(Environment.NewLine, _log.Visible.Where(chosen.Contains).Select(l => l.Raw));
        await clipboard.SetTextAsync(text).ConfigureAwait(true);
    }

    /// <summary>Ctrl+C: the selected rows as "key = value", in list order.</summary>
    private async void OnDumpKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || DataContext is not DiagnosticsPageViewModel page
            || DumpList.SelectedItems is not { Count: > 0 } selected || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        e.Handled = true;
        await clipboard.SetTextAsync(page.Dump.CopyText(selected.OfType<DumpRowViewModel>())).ConfigureAwait(true);
    }

    private async void OnExportDump(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DiagnosticsPageViewModel page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.DumpExport,
            SuggestedFileName = page.Dump.SuggestedFileName + ".html",
            DefaultExtension = "html",
            FileTypeChoices =
            [
                new FilePickerFileType(Strings.DumpFileTypeHtml) { Patterns = ["*.html"] },
                new FilePickerFileType(Strings.LogFileType) { Patterns = ["*.txt"] },
            ],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is { } path)
        {
            await page.Dump.ExportAsync(path).ConfigureAwait(true);
        }
    }

    private async void OnSaveBatteryReport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DiagnosticsPageViewModel page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.BatteryReportSave,
            SuggestedFileName = page.Battery.SuggestedFileName + ".html",
            DefaultExtension = "html",
            FileTypeChoices = [new FilePickerFileType(Strings.BatteryReportFileType) { Patterns = ["*.html"] }],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is { } path)
        {
            await page.Battery.SaveAsync(path).ConfigureAwait(true);
        }
    }

    private async void OnExportLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DiagnosticsPageViewModel page || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.LogExport,
            SuggestedFileName = $"logcat-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType(Strings.LogFileType) { Patterns = ["*.txt"] }],
        }).ConfigureAwait(true);

        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllLinesAsync(path, page.Log.RawLines()).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning("Log export failed: {Error}", ex.GetType().Name);
        }
    }
}
