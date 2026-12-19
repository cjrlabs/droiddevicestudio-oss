using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Looks into one device's backup on the PC: overview and clean-up, the mirrored files (copy, open, put back on the
/// phone), and contacts, messages, calls and settings of a backup run (decrypted in memory only).
/// </summary>
public sealed partial class BackupBrowserViewModel(IBackupService backup, ICommandLog log, Func<DeviceItemViewModel?> device, Action changed) : ObservableObject
{
    private BackupFolder? _folder;
    private CancellationTokenSource? _work;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    public string Title => _folder?.Manifest.DeviceName ?? "";

    internal void Open(BackupFolder folder)
    {
        _folder = folder;
        SelectedTab = 0;
        Message = null;
        Error = null;
        ConfirmingDelete = null;
        SearchText = null;
        RefreshOverview();
        OpenFolder(null);
        Runs = [.. folder.Manifest.Snapshots.Where(s => s.Folder.Length > 0).OrderByDescending(s => s.Created).Select(s => new SnapshotItemViewModel(s))];
        SelectedRun = Runs.Count > 0 ? Runs[0] : null;
        OnPropertyChanged(nameof(Title));
        IsOpen = true;
    }

    [RelayCommand]
    private void Close()
    {
        _work?.Cancel();
        ClearPersonal();
        IsOpen = false;
    }

    // ---- Messages to the user ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(OpenSelectedCommand), nameof(RestoreSelectedCommand), nameof(CancelWorkCommand))]
    public partial bool IsBusy { get; private set; }

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    public partial string? ProgressText { get; private set; }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void CancelWork() => _work?.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> work, string failed)
    {
        using var cts = new CancellationTokenSource();
        _work = cts;
        IsBusy = true;
        Message = null;
        Error = null;
        try
        {
            await work(cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Message = Strings.BrowserCancelled;
        }
#pragma warning disable CA1031 // Shown in the browser.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var serial = device()?.Serial;
            Error = UserError.From(failed, ex, serial is null ? null : CommandLogText.Format(log.GetEntries(serial), 8));
        }
        finally
        {
            _work = null;
            IsBusy = false;
            ProgressText = null;
        }
    }

    private static string Format(CompositeFormat format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    // ---- Overview and clean-up ----

    [ObservableProperty]
    public partial IReadOnlyList<SnapshotItemViewModel> Runs { get; private set; } = [];

    public string OverviewText
    {
        get
        {
            if (_folder is not { Manifest: var m })
            {
                return "";
            }

            var last = (m.LastBackup ?? m.Created).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            return Format(Formats.BrowserOverview, last, m.Files.Count, Formats.Bytes(m.Files.Sum(f => f.Size)), m.Apps.Count, Formats.Bytes(m.Apps.Sum(a => a.Size)));
        }
    }

    public string DeviceText => _folder is { Manifest: var m } ? string.Join(" · ", new[] { m.Manufacturer, m.Model }.Where(s => !string.IsNullOrWhiteSpace(s))) : "";

    public string FolderPath => _folder?.Path ?? "";

    private void RefreshOverview()
    {
        OnPropertyChanged(nameof(OverviewText));
        OnPropertyChanged(nameof(DeviceText));
        OnPropertyChanged(nameof(FolderPath));
    }

    [RelayCommand]
    private void ShowFolder()
    {
        if (_folder is not null)
        {
            UrlLauncher.Open(_folder.Path);
        }
    }

    /// <summary>The run whose delete waits for confirmation; <see cref="DeleteAll"/> for the whole backup.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingDelete), nameof(DeleteText))]
    public partial object? ConfirmingDelete { get; private set; }

    private static readonly object DeleteAll = new();

    public bool IsConfirmingDelete => ConfirmingDelete is not null;

    public string DeleteText => ConfirmingDelete switch
    {
        SnapshotItemViewModel run => Format(Formats.BrowserDeleteRunConfirm, run.Snapshot.Created.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
        not null when _folder is { } folder => Format(Formats.BrowserDeleteBackupConfirm, folder.Manifest.DeviceName,
            Formats.Bytes(folder.Manifest.Files.Sum(f => f.Size) + folder.Manifest.Apps.Sum(a => a.Size))),
        _ => "",
    };

    [RelayCommand]
    private void AskDeleteRun(SnapshotItemViewModel run) => ConfirmingDelete = run;

    [RelayCommand]
    private void AskDeleteBackup() => ConfirmingDelete = DeleteAll;

    [RelayCommand]
    private void CancelDelete() => ConfirmingDelete = null;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (_folder is not { } folder || ConfirmingDelete is not { } target)
        {
            return;
        }

        ConfirmingDelete = null;
        if (target is SnapshotItemViewModel run)
        {
            await RunAsync(async _ =>
            {
                await Task.Run(() => backup.DeleteSnapshot(folder, run.Snapshot), CancellationToken.None).ConfigureAwait(true);
                if (SelectedRun == run)
                {
                    SelectedRun = null;
                }

                Runs = [.. Runs.Where(r => r != run)];
                SelectedRun ??= Runs.Count > 0 ? Runs[0] : null;
                Message = Strings.BrowserRunDeleted;
                changed();
            }, Strings.BrowserDeleteFailed).ConfigureAwait(true);
            return;
        }

        await RunAsync(async _ =>
        {
            ProgressText = Strings.BrowserDeleting;
            await Task.Run(() => backup.DeleteBackup(folder), CancellationToken.None).ConfigureAwait(true);
            changed();
            Close();
        }, Strings.BrowserDeleteFailed).ConfigureAwait(true);
    }

    public void Dispose() => _work?.Cancel();
}
