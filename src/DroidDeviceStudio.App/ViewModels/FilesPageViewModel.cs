using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.Settings;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Files;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>What the edit card below the toolbar is doing.</summary>
public enum FileEdit
{
    None,
    NewFolder,
    Rename,
    Delete,
}

public enum FileSort
{
    Name,
    Size,
    Modified,
}

/// <summary>
/// The shared storage of the selected device: one folder at a time, with breadcrumbs, copy in both directions,
/// new folder, rename and delete. Follows the selected device like the apps page.
/// </summary>
public sealed partial class FilesPageViewModel : PageViewModel, IDisposable
{
    private readonly IFileService _files;
    private readonly AppSettings _settings;
    private readonly ICommandLog _log;
    private IReadOnlyList<RemoteEntry> _entries = [];
    private List<FileItemViewModel> _selection = [];
    private string? _loadedSerial;
    private string? _serial;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _transferCancel;
    private DeviceItemViewModel? _watched;

    public FilesPageViewModel(DevicesViewModel devices, IFileService files, AppSettings settings, ICommandLog log)
    {
        Devices = devices;
        _files = files;
        _settings = settings;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
        settings.PropertyChanged += OnSettingsChanged;

        // Copies opened on the PC last time.
        OpenCopies.Clean();
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability ----

    public string? UnavailableText => Device is null
        ? Strings.FilesNeedDevice
        : Device.Feature(Features.FileBrowse) is { IsEnabled: false } state ? state.Reason ?? Strings.FilesNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    // ---- Where we are ----

    public ObservableCollection<VolumeItemViewModel> Volumes { get; } = [];

    [ObservableProperty]
    public partial VolumeItemViewModel? SelectedVolume { get; set; }

    public bool HasSeveralVolumes => Volumes.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoUp), nameof(CurrentName), nameof(DropText), nameof(IsReadOnly), nameof(CanWrite))]
    public partial string? CurrentFolder { get; private set; }

    /// <summary>The system area (expert mode): look, open and copy to the PC; nothing is changed there.</summary>
    public bool IsReadOnly => CurrentFolder is { } folder && !RemoteFiles.IsSharedStorage(folder, allowRoot: true);

    /// <summary>Upload, new folder, rename, delete.</summary>
    public bool CanWrite => CanAct && !IsReadOnly;

    public ObservableCollection<BreadcrumbViewModel> Breadcrumbs { get; } = [];

    public bool CanGoUp => SelectedVolume is { } volume && CurrentFolder is { } folder && folder != volume.Volume.Path;

    /// <summary>The folder name, or the volume name at its root.</summary>
    public string CurrentName => Breadcrumbs.LastOrDefault()?.Name ?? "";

    public string DropText => string.Format(CultureInfo.CurrentCulture, Formats.FilesDropHere, CurrentName);

    // ---- List ----

    public ObservableCollection<FileItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    public partial bool ShowHidden { get; set; }

    [ObservableProperty]
    public partial FileSort Sort { get; private set; }

    [ObservableProperty]
    public partial bool SortDescending { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowList), nameof(CanAct))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowEmpty), nameof(ShowList))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsLoaded => CurrentFolder is not null && _loadedSerial is not null;

    public bool ShowList => IsLoaded && !HasError && Items.Count > 0;

    public bool ShowEmpty => IsLoaded && !IsLoading && !HasError && Items.Count == 0;

    public string EmptyText => !string.IsNullOrWhiteSpace(SearchText) ? Strings.FilesNoMatch
        : !ShowHidden && _entries.Count > 0 ? Strings.FilesOnlyHidden
        : Strings.FilesEmpty;

    public string CountText => _selection.Count > 0
        ? string.Format(CultureInfo.CurrentCulture, Formats.FilesSelected, _selection.Count)
        : string.Format(CultureInfo.CurrentCulture, Formats.FilesCount, Items.Count);

    // ---- Selection (set by the view; the ListBox selects several) ----

    public bool HasSelection => _selection.Count > 0;

    public bool HasSingleSelection => _selection.Count == 1;

    public void SetSelection(IEnumerable<FileItemViewModel> selected)
    {
        _selection = [.. selected];
        if (Edit is FileEdit.Rename or FileEdit.Delete)
        {
            Edit = FileEdit.None;
        }

        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasSingleSelection));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanOpenOnPc));
        OnPropertyChanged(nameof(CountText));
    }

    // ---- Actions ----

    /// <summary>Nothing else is running: no load, no copy, no rename/delete.</summary>
    public bool CanAct => IsLoaded && !IsLoading && !IsTransferring && !IsBusy;

    /// <summary>Folders of the kernel views (/proc, /sys, /dev) never: their trees are endless.</summary>
    public bool CanDownload => HasSelection && _selection.Any(s => s.Entry.Kind != RemoteEntryKind.Other)
        && !_selection.Any(s => s.Entry.IsDirectory && RemoteFiles.IsPseudoFileSystem(s.Entry.Path));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(IsNaming), nameof(IsConfirmingDelete), nameof(EditConfirmLabel), nameof(DeleteText), nameof(ShowDeleteAndroidHint))]
    public partial FileEdit Edit { get; private set; }

    public bool IsEditing => Edit != FileEdit.None;

    public bool IsNaming => Edit is FileEdit.NewFolder or FileEdit.Rename;

    public bool IsConfirmingDelete => Edit == FileEdit.Delete;

    public string EditConfirmLabel => Edit == FileEdit.Rename ? Strings.FilesRename : Strings.FilesCreate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblemText), nameof(HasNameProblem), nameof(CanConfirmName))]
    public partial string? EditName { get; set; }

    /// <summary>Checked while typing, so the user knows before pressing the button.</summary>
    public string? NameProblemText
    {
        get
        {
            if (!IsNaming || EditName is null)
            {
                return null;
            }

            var name = EditName.Trim();
            return RemoteFiles.CheckName(name) switch
            {
                NameProblem.Empty => Strings.FilesNameEmpty,
                NameProblem.InvalidCharacters => Strings.FilesNameInvalid,
                NameProblem.TooLong => Strings.FilesNameTooLong,
                _ when _entries.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)
                                         && !(Edit == FileEdit.Rename && _selection.FirstOrDefault()?.Entry.Name == e.Name)) => Strings.FilesNameTaken,
                _ => null,
            };
        }
    }

    public bool HasNameProblem => NameProblemText is not null && !string.IsNullOrEmpty(EditName);

    public bool CanConfirmName => IsNaming && NameProblemText is null;

    public string DeleteText => _selection switch
    {
        [{ Entry.IsDirectory: true } one] => Format(Formats.FilesConfirmDeleteFolder, one.Name),
        [var one] => Format(Formats.FilesConfirmDelete, one.Name),
        var many => Format(Formats.FilesConfirmDeleteMany, many.Count.ToString(CultureInfo.CurrentCulture)),
    };

    /// <summary>Deleting inside Android/ breaks apps more easily than anywhere else: say so.</summary>
    public bool ShowDeleteAndroidHint => IsConfirmingDelete && SelectedVolume is { } volume
        && _selection.Any(s => RemoteFiles.IsInside(s.Entry.Path, RemoteFiles.Combine(volume.Volume.Path, "Android")) || (s.Entry.IsDirectory && s.Name == "Android"));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionMessage))]
    public partial string? ActionMessage { get; private set; }

    public bool HasActionMessage => ActionMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    public partial UserError? ActionError { get; private set; }

    public bool HasActionError => ActionError is not null;

    [RelayCommand]
    private void AskNewFolder()
    {
        if (!CanWrite)
        {
            return;
        }

        ClearMessages();
        Edit = FileEdit.NewFolder;
        EditName = RemoteFiles.UniqueName(Strings.FilesNewFolderDefault, true, n => _entries.Any(e => string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase)));
    }

    [RelayCommand]
    private void AskRename()
    {
        if (_selection is [var one] && CanWrite)
        {
            ClearMessages();
            Edit = FileEdit.Rename;
            EditName = one.Name;
        }
    }

    [RelayCommand]
    private void AskDelete()
    {
        if (HasSelection && CanWrite)
        {
            ClearMessages();
            Edit = FileEdit.Delete;
        }
    }

    [RelayCommand]
    private void CancelEdit()
    {
        Edit = FileEdit.None;
        EditName = null;
    }

    [RelayCommand]
    private async Task ConfirmEditAsync()
    {
        if (Device is not { } device || CurrentFolder is not { } folder || !CanWrite || (IsNaming && !CanConfirmName))
        {
            return;
        }

        var edit = Edit;
        var name = EditName?.Trim() ?? "";
        var targets = _selection.Select(s => s.Entry).ToList();
        Edit = FileEdit.None;
        IsBusy = true;
        string? select = null;
        try
        {
            switch (edit)
            {
                case FileEdit.NewFolder:
                    select = RemoteFiles.NameOf(await _files.CreateFolderAsync(device.Serial, folder, name, CancellationToken.None).ConfigureAwait(true));
                    ActionMessage = Format(Formats.FilesCreated, name);
                    break;
                case FileEdit.Rename when targets is [var one]:
                    select = RemoteFiles.NameOf(await _files.RenameAsync(device.Serial, one.Path, name, CancellationToken.None).ConfigureAwait(true));
                    ActionMessage = Format(Formats.FilesRenamed, name);
                    break;
                case FileEdit.Delete when targets.Count > 0:
                    await _files.DeleteAsync(device.Serial, [.. targets.Select(t => t.Path)], CancellationToken.None).ConfigureAwait(true);
                    ActionMessage = targets is [var single]
                        ? Format(Formats.FilesDeleted, single.Name)
                        : Format(Formats.FilesDeletedMany, targets.Count.ToString(CultureInfo.CurrentCulture));
                    break;
            }
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ActionError = FileError(edit == FileEdit.Delete ? Strings.FilesDeleteFailed : Strings.FilesActionFailed, ex);
        }
        finally
        {
            IsBusy = false;
            EditName = null;
        }

        await LoadAsync(select).ConfigureAwait(true);
    }

    // ---- Copying ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsTransferring { get; private set; }

    [ObservableProperty]
    public partial string? TransferText { get; private set; }

    [ObservableProperty]
    public partial string? TransferAmount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferValue), nameof(IsTransferIndeterminate))]
    public partial double? TransferPercent { get; private set; }

    public double TransferValue => TransferPercent ?? 0;

    public bool IsTransferIndeterminate => TransferPercent is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMessage))]
    public partial string? TransferMessage { get; private set; }

    public bool HasTransferMessage => TransferMessage is not null;

    /// <summary>After a copy to the PC: what "Show in folder" selects in Explorer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowDownloaded))]
    public partial string? DownloadedPath { get; private set; }

    public bool CanShowDownloaded => DownloadedPath is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferError))]
    public partial UserError? TransferError { get; private set; }

    public bool HasTransferError => TransferError is not null;

    [RelayCommand]
    private void CancelTransfer() => _transferCancel?.Cancel();

    [RelayCommand]
    private void ShowDownloaded()
    {
        if (DownloadedPath is { } path)
        {
            UrlLauncher.ShowInFolder(path);
        }
    }

    /// <summary>Copies the picked or dropped files and folders into the current folder.</summary>
    public async Task UploadAsync(IReadOnlyList<string> localPaths)
    {
        ArgumentNullException.ThrowIfNull(localPaths);
        if (Device is not { } device || CurrentFolder is not { } folder || !CanWrite || localPaths.Count == 0)
        {
            return;
        }

        string? select = null;
        await TransferAsync(upload: true, async (progress, token) =>
        {
            var result = await _files.UploadAsync(device.Serial, localPaths, folder, progress, token).ConfigureAwait(true);
            select = RemoteFiles.NameOf(result.Target);
            TransferMessage = string.Format(CultureInfo.CurrentCulture, Formats.FilesUploaded, result.Files, Formats.Bytes(result.Bytes));
        }, Strings.FilesUploadFailed).ConfigureAwait(true);
        await LoadAsync(select).ConfigureAwait(true);
    }

    /// <summary>Copies the selection into <paramref name="localFolder"/> (picked in the folder dialog).</summary>
    public async Task DownloadAsync(string localFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(localFolder);
        if (Device is not { } device || !CanAct || !CanDownload)
        {
            return;
        }

        var entries = _selection.Select(s => s.Entry).ToList();
        await TransferAsync(upload: false, async (progress, token) =>
        {
            var result = await _files.DownloadAsync(device.Serial, entries, localFolder, progress, token).ConfigureAwait(true);
            TransferMessage = string.Format(CultureInfo.CurrentCulture, Formats.FilesDownloaded, result.Files, Formats.Bytes(result.Bytes));
            DownloadedPath = result.Target;
        }, Strings.FilesDownloadFailed).ConfigureAwait(true);
    }

    private async Task TransferAsync(bool upload, Func<IProgress<FileTransferProgress>, CancellationToken, Task> work, string failed)
    {
        using var cancel = new CancellationTokenSource();
        _transferCancel = cancel;
        ClearMessages();
        Edit = FileEdit.None;
        IsTransferring = true;
        TransferText = Strings.FilesTransferPreparing;
        TransferAmount = null;
        TransferPercent = null;

        // Progress from the copy loop can come very often (every 64 KB): the UI updates at most every 100 ms.
        var lastUpdate = DateTime.MinValue;
        var progress = new Progress<FileTransferProgress>(p =>
        {
            var now = DateTime.UtcNow;
            if (!IsTransferring || ((now - lastUpdate).TotalMilliseconds < 100 && p.Done < p.Total))
            {
                return;
            }

            lastUpdate = now;
            if (p.CurrentName.Length > 0)
            {
                TransferText = Format(upload ? Formats.FilesTransferUploading : Formats.FilesTransferDownloading, p.CurrentName);
            }

            TransferAmount = string.Format(CultureInfo.CurrentCulture, Formats.FilesTransferAmount, Formats.Bytes(p.Done), Formats.Bytes(p.Total));
            TransferPercent = p.Fraction * 100;
        });

        try
        {
            await work(progress, cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            TransferError = FileError(failed, ex);
        }
        finally
        {
            _transferCancel = null;
            IsTransferring = false;
            TransferPercent = null;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    private UserError FileError(string message, Exception ex)
    {
        var error = UserError.From(message, ex, CommandsText);
        var hint = ex is RemoteFileException remote
            ? remote.Problem switch
            {
                RemoteFileProblem.NotFound => Strings.FilesHintNotFound,
                RemoteFileProblem.AccessDenied when IsReadOnly => Strings.FilesHintSystemDenied,
                RemoteFileProblem.AccessDenied => Strings.FilesHintAccessDenied,
                RemoteFileProblem.AlreadyExists => Strings.FilesNameTaken,
                RemoteFileProblem.NoSpace => Strings.FilesHintNoSpace,
                RemoteFileProblem.ReadOnly => Strings.FilesHintReadOnly,
                _ => null,
            }
            : null;
        return hint is null ? error : error with { Hint = hint };
    }

    private void ClearMessages()
    {
        ActionMessage = null;
        ActionError = null;
        TransferMessage = null;
        TransferError = null;
        DownloadedPath = null;
    }

    /// <summary>"Show details": the commands sent to this device.</summary>
    public string CommandsText => Device is null ? "" : CommandLogText.Format(_log.GetEntries(Device.Serial), 40);

    private static string Format(CompositeFormat format, string value) => string.Format(CultureInfo.CurrentCulture, format, value);

    // ---- Navigation ----

    public override void OnNavigatedTo() => Sync();

    private string? _pendingFolder;

    /// <summary>
    /// From the storage page: opens a folder of the internal storage ("DCIM", "Android/media"). Call after navigating
    /// here; while the volumes are still loading, the load opens it.
    /// </summary>
    public void ShowFolder(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        _pendingFolder = relativePath;
        if (_loadedSerial is not null && _loadedSerial == Device?.Serial && TakePendingFolder())
        {
            _ = LoadAsync();
        }
    }

    private bool TakePendingFolder()
    {
        var relative = _pendingFolder;
        _pendingFolder = null;
        if (relative is null || Volumes.FirstOrDefault(v => v.Volume.IsInternal) is not { } volume)
        {
            return false;
        }

        SelectVolume(volume);
        CurrentFolder = RemoteFiles.Combine(volume.Volume.Path, relative);
        SearchText = null;
        Edit = FileEdit.None;
        ClearMessages();
        UpdateBreadcrumbs();
        return true;
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private Task GoUpAsync() => CanGoUp && CurrentFolder is { } folder ? OpenFolderAsync(RemoteFiles.Parent(folder)) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenBreadcrumbAsync(BreadcrumbViewModel? crumb) => crumb is null ? Task.CompletedTask : OpenFolderAsync(crumb.Path);

    /// <summary>Double click / Enter: folders open in the list, files with their program on the PC.</summary>
    public Task OpenAsync(FileItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (IsTransferring)
        {
            return Task.CompletedTask;
        }

        return item.Entry.Kind switch
        {
            RemoteEntryKind.Directory => OpenFolderAsync(item.Entry.Path),
            RemoteEntryKind.File => OpenOnPcAsync(item.Entry),
            _ => Task.CompletedTask,
        };
    }

    public bool CanOpenOnPc => CanAct && _selection is [{ Entry.Kind: RemoteEntryKind.File }];

    /// <summary>CanAct is raised from several places; the open button follows it.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(CanAct))
        {
            OnPropertyChanged(nameof(CanOpenOnPc));
            OnPropertyChanged(nameof(CanWrite));
        }
    }

    [RelayCommand]
    private Task OpenSelectedOnPcAsync() => CanOpenOnPc ? OpenOnPcAsync(_selection[0].Entry) : Task.CompletedTask;

    /// <summary>
    /// Copies the file into the temp folder and opens it with its Windows program. It is a copy: changes stay on the
    /// PC, which the message says. Programs and scripts are not started.
    /// </summary>
    private async Task OpenOnPcAsync(RemoteEntry entry)
    {
        if (Device is not { } device || !CanAct)
        {
            return;
        }

        ClearMessages();
        if (!OpenCopies.IsSafeToOpen(entry.Name))
        {
            ActionError = UserError.Plain(Format(Formats.FilesOpenBlocked, entry.Name));
            return;
        }

        await TransferAsync(upload: false, async (progress, token) =>
        {
            var folder = OpenCopies.NewFolder();
            var result = await _files.DownloadAsync(device.Serial, [entry], folder, progress, token).ConfigureAwait(true);
            if (!File.Exists(result.Target))
            {
                throw new FileNotFoundException("The copy is missing.", entry.Name);
            }

            UrlLauncher.Open(result.Target);
            TransferMessage = Format(Formats.FilesOpened, entry.Name);
        }, Strings.FilesOpenFailed).ConfigureAwait(true);
    }

    [RelayCommand]
    private void SortBy(FileSort sort)
    {
        // Same column again flips the direction; a new column starts the natural way (newest/largest first).
        SortDescending = Sort == sort ? !SortDescending : sort != FileSort.Name;
        Sort = sort;
        Rebuild(_selection.Select(s => s.Name).ToHashSet(StringComparer.Ordinal));
    }

    private Task OpenFolderAsync(string folder)
    {
        CurrentFolder = folder;
        SearchText = null;
        Edit = FileEdit.None;
        ClearMessages();
        UpdateBreadcrumbs();
        return LoadAsync();
    }

    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        if (SelectedVolume is not { } volume || CurrentFolder is not { } folder)
        {
            return;
        }

        Breadcrumbs.Add(new BreadcrumbViewModel(volume.Name, volume.Volume.Path, false));
        var root = volume.Volume.Path.TrimEnd('/');
        if (folder.Length > root.Length + 1)
        {
            var path = volume.Volume.Path;
            foreach (var part in folder[(root.Length + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path = RemoteFiles.Combine(path, part);
                Breadcrumbs.Add(new BreadcrumbViewModel(part, path, true));
            }
        }

        OnPropertyChanged(nameof(CurrentName));
        OnPropertyChanged(nameof(DropText));
    }

    private async Task LoadAsync(string? select = null)
    {
        if (Device is not { } device || IsUnavailable)
        {
            return;
        }

        _load?.Cancel();
        var load = new CancellationTokenSource();
        _load = load;
        var token = load.Token;
        IsLoading = true;
        Error = null;
        try
        {
            if (_loadedSerial != device.Serial || Volumes.Count == 0)
            {
                var volumes = await _files.GetVolumesAsync(device.Serial, token).ConfigureAwait(true);
                Volumes.Clear();
                foreach (var volume in volumes)
                {
                    Volumes.Add(new VolumeItemViewModel(volume));
                }

                if (_settings.ExpertMode)
                {
                    Volumes.Add(VolumeItemViewModel.System);
                }

                OnPropertyChanged(nameof(HasSeveralVolumes));
                _loadedSerial = device.Serial;
                SelectVolume(Volumes.FirstOrDefault());
                TakePendingFolder();
            }

            if (CurrentFolder is not { } folder)
            {
                return;
            }

            var keep = select is not null ? [select] : _selection.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            _entries = await _files.ListAsync(device.Serial, folder, token).ConfigureAwait(true);
            if (CurrentFolder == folder)
            {
                Rebuild(keep);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _entries = [];
            Rebuild(null);
            Error = FileError(Strings.FilesLoadFailed, ex);
        }
        finally
        {
            // Only the newest load ends the loading state; a replaced one leaves it to its successor.
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
                _load = null;
            }

            load.Dispose();

            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(ShowList));
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(CanAct));
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    /// <summary>The view selects these names again after a rebuild (keeps the selection across refreshes).</summary>
    public IReadOnlySet<string> SelectAfterRebuild { get; private set; } = new HashSet<string>();

    /// <summary>Raised after <see cref="Items"/> was rebuilt, so the view can restore the selection.</summary>
    public event EventHandler? ItemsRebuilt;

    private void Rebuild(IReadOnlySet<string>? keep)
    {
        var search = SearchText?.Trim();
        IEnumerable<RemoteEntry> visible = _entries.Where(e => ShowHidden || !e.IsHidden);
        if (!string.IsNullOrEmpty(search))
        {
            visible = visible.Where(e => e.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        }

        var comparer = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        var folders = visible.OrderByDescending(e => e.IsDirectory);
        var sorted = (Sort, SortDescending) switch
        {
            (FileSort.Size, false) => folders.ThenBy(e => e.Size).ThenBy(e => e.Name, comparer),
            (FileSort.Size, true) => folders.ThenByDescending(e => e.Size).ThenBy(e => e.Name, comparer),
            (FileSort.Modified, false) => folders.ThenBy(e => e.Modified).ThenBy(e => e.Name, comparer),
            (FileSort.Modified, true) => folders.ThenByDescending(e => e.Modified).ThenBy(e => e.Name, comparer),
            (_, true) => folders.ThenByDescending(e => e.Name, comparer),
            _ => folders.ThenBy(e => e.Name, comparer),
        };

        Items.Clear();
        foreach (var entry in sorted)
        {
            Items.Add(new FileItemViewModel(entry));
        }

        SelectAfterRebuild = keep ?? new HashSet<string>();
        _selection = [.. Items.Where(i => SelectAfterRebuild.Contains(i.Name))];
        ItemsRebuilt?.Invoke(this, EventArgs.Empty);
        SetSelection(_selection);
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CountText));
    }

    private void SelectVolume(VolumeItemViewModel? volume)
    {
        _switchingVolume = true;
        SelectedVolume = volume;
        _switchingVolume = false;
        CurrentFolder = volume?.Volume.Path;
        UpdateBreadcrumbs();
    }

    private bool _switchingVolume;

    partial void OnSelectedVolumeChanged(VolumeItemViewModel? value)
    {
        if (!_switchingVolume && value is not null)
        {
            _ = OpenFolderAsync(value.Volume.Path);
        }
    }

    partial void OnSearchTextChanged(string? value) => Rebuild(_selection.Select(s => s.Name).ToHashSet(StringComparer.Ordinal));

    partial void OnShowHiddenChanged(bool value) => Rebuild(_selection.Select(s => s.Name).ToHashSet(StringComparer.Ordinal));

    // ---- Following the selected device ----

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Sync();
        }
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            Sync();
        }
    }

    private void Sync()
    {
        if (_watched != Device)
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnDeviceChanged;
            }

            _watched = Device;
            if (_watched is not null)
            {
                _watched.PropertyChanged += OnDeviceChanged;
            }
        }

        // Compared with the device the page shows, not the one whose volumes are loaded: while the first load runs,
        // the device sends snapshot updates, and those must not cancel it.
        if (Device?.Serial != _serial)
        {
            // Another device: start at its internal storage.
            _serial = Device?.Serial;
            _load?.Cancel();
            _load = null;
            IsLoading = false;
            _transferCancel?.Cancel();
            _loadedSerial = null;
            _entries = [];
            Volumes.Clear();
            SelectVolume(null);
            Edit = FileEdit.None;
            Error = null;
            ClearMessages();
            Rebuild(null);
        }

        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanAct));

        if (IsAvailable && _loadedSerial is null && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Expert mode on or off: the system area appears or goes (and the page leaves it).</summary>
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettings.ExpertMode) || Volumes.Count == 0)
        {
            return;
        }

        var has = Volumes.Contains(VolumeItemViewModel.System);
        if (_settings.ExpertMode && !has)
        {
            Volumes.Add(VolumeItemViewModel.System);
        }
        else if (!_settings.ExpertMode && has)
        {
            var leave = SelectedVolume == VolumeItemViewModel.System;
            Volumes.Remove(VolumeItemViewModel.System);
            if (leave)
            {
                SelectVolume(Volumes.FirstOrDefault());
                _ = LoadAsync();
            }
        }

        OnPropertyChanged(nameof(HasSeveralVolumes));
    }

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        _settings.PropertyChanged -= OnSettingsChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _load?.Cancel();
        _load?.Dispose();
        OpenCopies.Clean();
    }
}

public sealed class VolumeItemViewModel(StorageVolume volume)
{
    /// <summary>The whole file system, read-only (expert mode).</summary>
    public static VolumeItemViewModel System { get; } = new(new StorageVolume(RemoteFiles.SystemRoot, false, "", null, null));

    public StorageVolume Volume { get; } = volume;

    public string Name { get; } = volume.Path == RemoteFiles.SystemRoot
        ? Strings.FilesSystemArea
        : volume.IsInternal
            ? Strings.FilesInternal
            : string.Format(CultureInfo.CurrentCulture, Formats.FilesSdCard, volume.Id);

    public string? SpaceText { get; } = volume is { TotalBytes: { } total, FreeBytes: { } free }
        ? string.Format(CultureInfo.CurrentCulture, Formats.FilesVolumeFree, Formats.Bytes(free), Formats.Bytes(total))
        : null;
}

/// <summary>One step of the path; <paramref name="ShowSeparator"/> draws the "›" before it.</summary>
public sealed record BreadcrumbViewModel(string Name, string Path, bool ShowSeparator);

public sealed class FileItemViewModel(RemoteEntry entry) : ViewModelBase
{
    private const string Dash = "–";

    public RemoteEntry Entry { get; } = entry;

    public string Name => Entry.Name;

    public bool IsDirectory => Entry.IsDirectory;

    public string SizeText => Entry.Kind == RemoteEntryKind.File ? Formats.Bytes(Entry.Size) : Dash;

    public string ModifiedText => Entry.Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string KindText => Entry.IsDirectory ? Strings.FilesFolder : Path.GetExtension(Entry.Name).TrimStart('.').ToUpperInvariant();

    public string AccessibleName => Entry.IsDirectory
        ? string.Format(CultureInfo.CurrentCulture, Formats.FilesAccessibleFolder, Name)
        : string.Format(CultureInfo.CurrentCulture, Formats.FilesAccessibleFile, Name, SizeText, ModifiedText);
}
