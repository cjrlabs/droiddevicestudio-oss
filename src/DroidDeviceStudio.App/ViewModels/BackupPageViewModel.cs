using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.Settings;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Full backup of the selected device into a folder per device (files and apps mirrored, contacts and messages per
/// run, optionally behind a password), and restore from any backup in the backup folder, also onto another phone.
/// </summary>
public sealed partial class BackupPageViewModel : PageViewModel, IDisposable
{
    /// <summary>Short passwords are guessed quickly; the vault can't stop that by itself.</summary>
    public const int MinPasswordLength = 8;

    private readonly IBackupService _backup;
    private readonly ICompanionService _companion;
    private readonly IFileService _files;
    private readonly IDeviceSettingsService _deviceSettings;
    private readonly AppSettings _settings;
    private readonly ICommandLog _log;
    private CancellationTokenSource? _work;
    private DeviceItemViewModel? _watched;
    private string? _serial;

    /// <summary>Finds this device's backup folder (from the hardware serial number, so it is the same over WLAN).</summary>
    private string? _deviceKey;
    private readonly bool _loadingChoices;

    public BackupPageViewModel(DevicesViewModel devices, IBackupService backup, ICompanionService companion, IFileService files,
        IDeviceSettingsService deviceSettings, AppSettings settings, ICommandLog log)
    {
        Devices = devices;
        _backup = backup;
        _companion = companion;
        _files = files;
        _deviceSettings = deviceSettings;
        _settings = settings;
        _log = log;
        _loadingChoices = true;
        var parts = settings.BackupParts;
        IncludeMedia = parts.Contains(BackupPart.Media);
        IncludeOtherFiles = parts.Contains(BackupPart.OtherFiles);
        IncludeApps = parts.Contains(BackupPart.Apps);
        IncludeContacts = parts.Contains(BackupPart.Contacts) && companion.IsAvailable;
        IncludeMessages = parts.Contains(BackupPart.Messages);
        IncludeSdCard = parts.Contains(BackupPart.SdCard);
        IncludeSettings = parts.Contains(BackupPart.Settings);
        _loadingChoices = false;
        Browser = new BackupBrowserViewModel(backup, log, () => Device, RefreshBackups);
        devices.PropertyChanged += OnDevicesChanged;
    }

    public DevicesViewModel Devices { get; }

    /// <summary>Looking into a backup (files, contacts, messages, settings), over the page.</summary>
    public BackupBrowserViewModel Browser { get; }

    [RelayCommand]
    private void Browse()
    {
        if (SelectedBackup is { } backup)
        {
            Browser.Open(backup.Folder);
        }
    }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability ----

    public string? UnavailableText => Device is null
        ? Strings.BackupNeedDevice
        : Device.Feature(Features.BackupCreate) is { IsEnabled: false } state ? state.Reason ?? Strings.BackupNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool HasDevice => !IsUnavailable;

    public string DeviceTitle => Device?.Title ?? "";

    // ---- Where ----

    public string BackupFolder => _settings.BackupFolder;

    internal void SetBackupFolder(string path)
    {
        _settings.BackupFolder = path;
        OnPropertyChanged(nameof(BackupFolder));
        RefreshBackups();
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        Directory.CreateDirectory(BackupFolder);
        UrlLauncher.Open(BackupFolder);
    }

    // ---- What ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeMedia { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeOtherFiles { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeApps { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint), nameof(HasPersonalData))]
    public partial bool IncludeContacts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint), nameof(HasPersonalData))]
    public partial bool IncludeMessages { get; set; }

    /// <summary>Only offered while a card is in the device; follows the two file choices above.</summary>
    [ObservableProperty]
    public partial bool IncludeSdCard { get; set; }

    partial void OnIncludeSdCardChanged(bool value) => SaveChoices();

    /// <summary>Tones, volumes, display and time settings, and the names of saved Wi-Fi networks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint), nameof(HasPersonalData))]
    public partial bool IncludeSettings { get; set; }

    partial void OnIncludeSettingsChanged(bool value) => SaveChoices();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSdCard), nameof(SdCardText))]
    public partial IReadOnlyList<string> SdCards { get; private set; } = [];

    public bool HasSdCard => SdCards.Count > 0;

    public string SdCardText => string.Format(CultureInfo.CurrentCulture, Formats.BackupPartSdCard, string.Join(", ", SdCards));

    private string? _volumesSerial;

    private async Task LoadSdCardsAsync(string serial)
    {
        _volumesSerial = serial;
        try
        {
            var volumes = await _files.GetVolumesAsync(serial, CancellationToken.None).ConfigureAwait(true);
            if (_volumesSerial == serial)
            {
                SdCards = [.. volumes.Where(v => !v.IsInternal).Select(v => v.Id)];
            }
        }
#pragma warning disable CA1031 // Without the list the choice just isn't offered.
        catch (Exception)
#pragma warning restore CA1031
        {
            if (_volumesSerial == serial)
            {
                SdCards = [];
            }
        }
    }

    partial void OnIncludeMediaChanged(bool value) => SaveChoices();

    partial void OnIncludeOtherFilesChanged(bool value) => SaveChoices();

    partial void OnIncludeAppsChanged(bool value) => SaveChoices();

    partial void OnIncludeContactsChanged(bool value) => SaveChoices();

    partial void OnIncludeMessagesChanged(bool value) => SaveChoices();

    private void SaveChoices()
    {
        if (_loadingChoices)
        {
            return;
        }

        var parts = new List<BackupPart>();
        if (IncludeMedia)
        {
            parts.Add(BackupPart.Media);
        }

        if (IncludeOtherFiles)
        {
            parts.Add(BackupPart.OtherFiles);
        }

        if (IncludeApps)
        {
            parts.Add(BackupPart.Apps);
        }

        if (IncludeContacts || !_companion.IsAvailable)
        {
            parts.Add(BackupPart.Contacts); // without the companion it stays ticked for when it's there
        }

        if (IncludeSdCard)
        {
            parts.Add(BackupPart.SdCard);
        }

        if (IncludeSettings)
        {
            parts.Add(BackupPart.Settings);
        }

        if (IncludeMessages)
        {
            parts.Add(BackupPart.Messages);
            parts.Add(BackupPart.Calls);
        }

        _settings.BackupParts = parts;
    }

    /// <summary>Contacts need the companion app, which this build doesn't have.</summary>
    public bool CanBackupContacts => _companion.IsAvailable;

    public bool ShowContactsUnavailable => !_companion.IsAvailable;

    public bool HasPersonalData => IncludeContacts || IncludeMessages || IncludeSettings;

    // ---- Password ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint), nameof(PasswordProblem), nameof(HasPasswordProblem))]
    public partial bool Encrypt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint), nameof(PasswordProblem), nameof(HasPasswordProblem))]
    public partial string? Password { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint), nameof(PasswordProblem), nameof(HasPasswordProblem))]
    public partial string? PasswordRepeat { get; set; }

    /// <summary>Shown under the password fields once something was typed.</summary>
    public string? PasswordProblem
    {
        get
        {
            if (!Encrypt || string.IsNullOrEmpty(Password))
            {
                return null;
            }

            if (Password.Length < MinPasswordLength)
            {
                return string.Format(CultureInfo.CurrentCulture, Formats.BackupPasswordTooShort, MinPasswordLength);
            }

            return !string.IsNullOrEmpty(PasswordRepeat) && PasswordRepeat != Password ? Strings.BackupPasswordMismatch : null;
        }
    }

    public bool HasPasswordProblem => PasswordProblem is not null;

    private bool PasswordReady => !Encrypt || !HasPersonalData || (Password is { Length: >= MinPasswordLength } && Password == PasswordRepeat);

    // ---- Running ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanRestore), nameof(IsIdle))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;

    public bool CanStart => HasDevice && !IsRunning && AnyPart && PasswordReady;

    private bool AnyPart => IncludeMedia || IncludeOtherFiles || IncludeApps || IncludeContacts || IncludeMessages || IncludeSettings;

    /// <summary>Why "Start backup" is greyed out.</summary>
    public string? StartHint => !HasDevice || IsRunning ? null
        : !AnyPart ? Strings.BackupChooseSomething
        : !PasswordReady ? Strings.BackupPasswordNeeded
        : null;

    [ObservableProperty]
    public partial string? StageText { get; private set; }

    [ObservableProperty]
    public partial string? ProgressText { get; private set; }

    /// <summary>0–100; null shows a running bar without a value.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate), nameof(ProgressPercent))]
    public partial double? Progress { get; private set; }

    public bool IsIndeterminate => Progress is null;

    public double ProgressPercent => Progress ?? 0;

    [RelayCommand]
    private void Cancel() => _work?.Cancel();

    /// <summary>What the last backup or restore did, one line each.</summary>
    public ObservableCollection<string> ResultLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string? ResultTitle { get; private set; }

    public bool HasResult => ResultTitle is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [RelayCommand]
    private void DismissResult()
    {
        ResultTitle = null;
        ResultLines.Clear();
        Error = null;
    }

    [RelayCommand]
    private async Task StartBackupAsync()
    {
        if (Device is not { } device || !CanStart)
        {
            return;
        }

        var work = new CancellationTokenSource();
        _work = work;
        IsRunning = true;
        Error = null;
        ResultTitle = null;
        ResultLines.Clear();
        StageText = Strings.BackupStagePreparing;
        ProgressText = null;
        Progress = null;
        var request = new BackupRequest(
            BackupFolder, device.Title, device.Snapshot.Manufacturer, device.Snapshot.Model,
            new BackupFolderNames(Strings.BackupFolderStorage, Strings.BackupFolderApps, Strings.BackupFolderSnapshots, Strings.BackupFolderSdCardFormat),
            IncludeMedia, IncludeOtherFiles, IncludeApps, IncludeContacts && _companion.IsAvailable, IncludeMessages,
            Encrypt && HasPersonalData ? Password : null, IncludeSdCard && HasSdCard, IncludeSettings);
        try
        {
            var result = await _backup.BackupAsync(device.Serial, request, new Progress<BackupProgress>(ShowProgress), work.Token).ConfigureAwait(true);
            ResultTitle = Strings.BackupDone;
            foreach (var line in Describe(result))
            {
                ResultLines.Add(line);
            }

            Password = null;
            PasswordRepeat = null;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            ResultTitle = Strings.BackupCancelled;
            ResultLines.Add(Strings.BackupCancelledHint);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.BackupFailed, ex, CommandsText);
        }
        finally
        {
            IsRunning = false;
            _work = null;
            work.Dispose();
            StageText = null;
            ProgressText = null;
            RefreshBackups();
        }
    }

    private void ShowProgress(BackupProgress p)
    {
        StageText = p.Stage switch
        {
            BackupStage.Files => Strings.BackupStageFiles,
            BackupStage.Apps => Strings.BackupStageApps,
            BackupStage.Contacts => Strings.BackupStageContacts,
            BackupStage.Messages => Strings.BackupStageMessages,
            BackupStage.Settings => Strings.BackupStageSettings,
            BackupStage.Saving => Strings.BackupStageSaving,
            _ => Strings.BackupStagePreparing,
        };
        Progress = p.Total > 0 ? Math.Clamp(100.0 * p.Done / p.Total, 0, 100) : null;
        ProgressText = p.Total <= 0 ? p.Current
            : p.Stage == BackupStage.Files
                ? string.Format(CultureInfo.CurrentCulture, Formats.BackupProgressBytes, Formats.Bytes(p.Done), Formats.Bytes(p.Total), p.Current ?? "")
                : string.Format(CultureInfo.CurrentCulture, Formats.BackupProgressCount, p.Done, p.Total, p.Current ?? "");
    }

    private IEnumerable<string> Describe(BackupRunResult result)
    {
        var s = result.Snapshot;
        if (IncludeMedia || IncludeOtherFiles)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultFiles, result.FilesCopied, Formats.Bytes(result.BytesCopied), result.FilesUnchanged);
            if (result.FilesFailed > 0)
            {
                yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultFilesFailed, result.FilesFailed);
            }
        }

        if (IncludeApps && s.Apps is { } apps)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultApps, apps, result.AppsSaved);
            if (result.AppsFailed > 0)
            {
                yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultAppsFailed, result.AppsFailed);
            }
        }

        if (s.Contacts is { } contacts)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultContacts, contacts);
        }

        if (s.Sms is not null || s.Calls is not null)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultMessages, (s.Sms ?? 0) + (s.Mms ?? 0), s.Calls ?? 0);
        }

        if (s.Settings is { } saved)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultSettings, saved, s.WifiNetworks ?? 0);
        }

        foreach (var (part, reason) in s.Skipped)
        {
            yield return SkipText(part, reason);
        }

        if (s.Encrypted)
        {
            yield return Strings.BackupResultEncrypted;
        }
    }

    internal static string SkipText(string part, string reason)
    {
        var name = part switch
        {
            nameof(BackupPart.Apps) => Strings.BackupPartApps,
            nameof(BackupPart.Contacts) => Strings.BackupPartContacts,
            nameof(BackupPart.Calls) => Strings.BackupPartCalls,
            nameof(BackupPart.Settings) => Strings.BackupPartSettings,
            _ => Strings.BackupPartMessages,
        };
        var why = reason switch
        {
            SkipReasons.Companion => Strings.BackupSkipCompanion,
            SkipReasons.Denied => Strings.BackupSkipDenied,
            _ => Strings.BackupSkipFailed,
        };
        return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultSkipped, name, why);
    }

    // ---- Existing backups and restore ----

    public ObservableCollection<BackupItemViewModel> Backups { get; } = [];

    public bool HasBackups => Backups.Count > 0;

    public bool ShowNoBackups => !HasBackups;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedBackup), nameof(CanRestore), nameof(IsOtherDevice), nameof(NeedsRestorePassword), nameof(HasSnapshots))]
    public partial BackupItemViewModel? SelectedBackup { get; set; }

    partial void OnSelectedBackupChanged(BackupItemViewModel? value) => SelectedSnapshot = value?.Snapshots.FirstOrDefault();

    public bool HasSelectedBackup => SelectedBackup is not null;

    public bool HasSnapshots => SelectedBackup is { Snapshots.Count: > 0 };

    /// <summary>Restoring another phone's backup (e.g. after switching phones).</summary>
    public bool IsOtherDevice => SelectedBackup is { } b && _deviceKey is { } key && b.Folder.Manifest.DeviceKey != key;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRestorePassword), nameof(CanRestore), nameof(ShowRestorePassword), nameof(CanCompareSettings))]
    public partial SnapshotItemViewModel? SelectedSnapshot { get; set; }

    partial void OnSelectedSnapshotChanged(SnapshotItemViewModel? value) => CloseSettingsCompare();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial bool RestoreFiles { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial bool RestoreApps { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore), nameof(NeedsRestorePassword))]
    public partial bool RestoreContacts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore), nameof(NeedsRestorePassword))]
    public partial bool RestoreMessages { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial string? RestorePassword { get; set; }

    public bool NeedsRestorePassword => SelectedSnapshot is { Snapshot.Encrypted: true } && (RestoreContacts || RestoreMessages);

    /// <summary>Also for comparing settings of an encrypted backup.</summary>
    public bool ShowRestorePassword => SelectedSnapshot is { Snapshot.Encrypted: true };

    public bool CanRestore => HasDevice && !IsRunning && SelectedBackup is not null
        && (RestoreFiles || RestoreApps || ((RestoreContacts || RestoreMessages) && SelectedSnapshot is not null))
        && (!NeedsRestorePassword || !string.IsNullOrEmpty(RestorePassword));

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (Device is not { } device || SelectedBackup is not { } backup || !CanRestore)
        {
            return;
        }

        var work = new CancellationTokenSource();
        _work = work;
        IsRunning = true;
        Error = null;
        ResultTitle = null;
        ResultLines.Clear();
        StageText = Strings.BackupStagePreparing;
        ProgressText = null;
        Progress = null;
        var request = new RestoreRequest(backup.Folder, SelectedSnapshot?.Snapshot, RestoreFiles, RestoreApps,
            RestoreContacts && SelectedSnapshot is { HasContacts: true }, RestoreMessages && SelectedSnapshot is { HasMessages: true }, RestorePassword);
        try
        {
            var progress = new Progress<RestoreProgress>(p =>
            {
                StageText = p.Stage switch
                {
                    RestoreStage.Files => Strings.RestoreStageFiles,
                    RestoreStage.Apps => Strings.RestoreStageApps,
                    RestoreStage.Messages => Strings.RestoreStageMessages,
                    RestoreStage.Contacts => Strings.RestoreStageContacts,
                    _ => Strings.BackupStagePreparing,
                };
                Progress = p.Total > 0 ? Math.Clamp(100.0 * p.Done / p.Total, 0, 100) : null;
                ProgressText = p.Total <= 0 ? p.Current
                    : p.Stage == RestoreStage.Files
                        ? string.Format(CultureInfo.CurrentCulture, Formats.BackupProgressBytes, Formats.Bytes(p.Done), Formats.Bytes(p.Total), p.Current ?? "")
                        : string.Format(CultureInfo.CurrentCulture, Formats.BackupProgressCount, p.Done, p.Total, p.Current ?? "");
            });
            var result = await _backup.RestoreAsync(device.Serial, request, progress, work.Token).ConfigureAwait(true);
            ResultTitle = Strings.RestoreDone;
            if (request.Files)
            {
                ResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultFiles, result.FilesRestored, result.FilesExisting));
                if (result.FilesFailed > 0)
                {
                    ResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.BackupResultFilesFailed, result.FilesFailed));
                }

                if (result.FilesNoCard > 0)
                {
                    ResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultNoCard, result.FilesNoCard));
                }
            }

            if (request.Apps)
            {
                ResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultApps, result.AppsInstalled, result.AppsCurrent));
                if (result.AppsFailed.Count > 0)
                {
                    ResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultAppsFailed, string.Join(", ", result.AppsFailed)));
                }

                if (result.AppsInstalled > 0)
                {
                    ResultLines.Add(Strings.RestoreAppsNoData);
                }
            }

            if (result.MessagesPath is { } path)
            {
                ResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultMessages, path.Replace("/sdcard/", "", StringComparison.Ordinal)));
            }

            if (result.ContactsImport is { } opened)
            {
                ResultLines.Add(opened ? Strings.RestoreResultContacts : Strings.RestoreResultContactsNoApp);
            }

            RestorePassword = null;
        }
        catch (VaultPasswordException)
        {
            Error = new UserError(Strings.RestoreWrongPassword, Strings.RestoreWrongPasswordHint, null);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            ResultTitle = Strings.RestoreCancelled;
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.RestoreFailed, ex, CommandsText);
        }
        finally
        {
            IsRunning = false;
            _work = null;
            work.Dispose();
            StageText = null;
            ProgressText = null;
        }
    }

    private void RefreshBackups()
    {
        var keep = SelectedBackup?.Folder.Path;
        var key = _deviceKey;
        Backups.Clear();
        IReadOnlyList<BackupFolder> found;
        try
        {
            found = BackupStore.List(BackupFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found = [];
        }

        foreach (var folder in found.OrderByDescending(f => f.Manifest.DeviceKey == key).ThenByDescending(f => f.Manifest.LastBackup))
        {
            Backups.Add(new BackupItemViewModel(folder, folder.Manifest.DeviceKey == key));
        }

        SelectedBackup = Backups.FirstOrDefault(b => b.Folder.Path == keep) ?? Backups.FirstOrDefault(b => b.IsThisDevice) ?? Backups.FirstOrDefault();
        OnPropertyChanged(nameof(HasBackups));
        OnPropertyChanged(nameof(ShowNoBackups));
    }

    public string CommandsText => Device is { } device ? CommandLogText.Format(_log.GetEntries(device.Serial), 30) : "–";

    // ---- Following the selected device ----

    public override void OnNavigatedTo()
    {
        // A card may have been put in or taken out meanwhile.
        _volumesSerial = null;
        Sync();
    }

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

        // A running backup keeps its device; switching the selection only changes what the page shows afterwards.
        if (!IsRunning)
        {
            _serial = Device?.Serial;
            _deviceKey = Device?.DeviceKey;
        }

        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(HasDevice));
        OnPropertyChanged(nameof(DeviceTitle));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(StartHint));
        OnPropertyChanged(nameof(CanRestore));
        OnPropertyChanged(nameof(CanCompareSettings));
        Browser.OnDeviceChanged();
        RefreshBackups();

        if (Device is { IsOk: true } device && !IsRunning && device.Serial != _volumesSerial)
        {
            _ = LoadSdCardsAsync(device.Serial);
        }
        else if (Device is not { IsOk: true })
        {
            _volumesSerial = null;
            SdCards = [];
        }
    }

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _work?.Cancel();
        Browser.Dispose();
    }
}

/// <summary>One device's backup in the list.</summary>
public sealed class BackupItemViewModel
{
    internal BackupItemViewModel(BackupFolder folder, bool isThisDevice)
    {
        Folder = folder;
        IsThisDevice = isThisDevice;
        Snapshots = [.. folder.Manifest.Snapshots.Where(s => s.Folder.Length > 0).OrderByDescending(s => s.Created).Select(s => new SnapshotItemViewModel(s))];
    }

    internal BackupFolder Folder { get; }

    public bool IsThisDevice { get; }

    public string Title => IsThisDevice
        ? string.Format(CultureInfo.CurrentCulture, Formats.BackupThisDevice, Folder.Manifest.DeviceName)
        : Folder.Manifest.DeviceName;

    public string Summary
    {
        get
        {
            var m = Folder.Manifest;
            var last = (m.LastBackup ?? m.Created).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            return string.Format(CultureInfo.CurrentCulture, Formats.BackupSummary, last, m.Files.Count, Formats.Bytes(m.Files.Sum(f => f.Size)), m.Apps.Count);
        }
    }

    public string Path => Folder.Path;

    public IReadOnlyList<SnapshotItemViewModel> Snapshots { get; }

    public override string ToString() => Title;
}

/// <summary>Contacts and messages of one backup run.</summary>
public sealed class SnapshotItemViewModel(BackupSnapshot snapshot)
{
    public BackupSnapshot Snapshot { get; } = snapshot;

    public bool HasContacts => Snapshot.Contacts is > 0;

    public bool HasMessages => Snapshot.Sms is not null || Snapshot.Calls is not null;

    public bool HasSettings => Snapshot.Settings is not null;

    public string Title
    {
        get
        {
            var date = Snapshot.Created.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            var text = string.Format(CultureInfo.CurrentCulture, Formats.BackupSnapshotTitle, date, Snapshot.Contacts ?? 0, (Snapshot.Sms ?? 0) + (Snapshot.Mms ?? 0), Snapshot.Calls ?? 0);
            return Snapshot.Encrypted ? "🔒 " + text : text;
        }
    }

    public override string ToString() => Title;
}
