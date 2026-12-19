using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>What the confirmation card is about to do.</summary>
public enum AppAction
{
    Disable,
    Uninstall,
    RemoveSystem,

    /// <summary>Undoes a remove; harmless, so it runs without asking.</summary>
    Restore,
}

/// <summary>
/// The apps of the selected device: list with search, details, disable/enable and uninstall. Follows the selected
/// device like the diagnostics page; which actions show is decided by the capability catalog.
/// </summary>
public sealed partial class AppsPageViewModel : PageViewModel, IDisposable
{
    private readonly IAppService _apps;
    private readonly IAppTransfer _transfer;
    private readonly ICompanionService _companion;
    private readonly ICommandLog _log;

    /// <summary>Icon pixels: 48 px in the detail pane, sharp at 200 % display scaling.</summary>
    private const int IconSize = 96;

    // Labels and icons of the loaded device, from the companion. Null labels: not (yet) loaded.
    private Dictionary<string, string>? _labels;
    private readonly Dictionary<string, Bitmap> _icons = new(StringComparer.Ordinal);
    private CancellationTokenSource? _enrich;
    private CancellationTokenSource? _transferCancel;
    private bool _exporting;
    private AppList? _list;
    private string? _loadedSerial;
    private CancellationTokenSource? _load;
    private DeviceItemViewModel? _watched;

    public AppsPageViewModel(DevicesViewModel devices, IAppService apps, IAppTransfer transfer, ICompanionService companion, ICommandLog log)
    {
        Devices = devices;
        _apps = apps;
        _transfer = transfer;
        _companion = companion;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability (capability catalog) ----

    /// <summary>Null when the list can be shown; else the sentence why not.</summary>
    public string? UnavailableText => Device is null
        ? Strings.AppsNeedDevice
        : Device.Feature(Features.AppList) is { IsEnabled: false } state ? state.Reason ?? Strings.AppsNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    /// <summary>The "Show system apps" switch exists only in expert mode.</summary>
    public bool CanShowSystemApps => Device?.Feature(Features.SystemAppList).IsVisible == true;

    // ---- List ----

    public ObservableCollection<AppItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    public partial bool ShowSystemApps { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowList))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowEmpty), nameof(ShowList))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsLoaded => _list is not null;

    public bool ShowList => IsLoaded && !HasError && Items.Count > 0;

    public bool ShowEmpty => IsLoaded && !IsLoading && !HasError && Items.Count == 0;

    /// <summary>Empty because of the search, or because the device has no apps of its own (common on fresh phones).</summary>
    public string EmptyText => !string.IsNullOrWhiteSpace(SearchText) ? Strings.AppsNoMatch : Strings.AppsNoneUser;

    /// <summary>On an empty list without system apps: say where the system apps are.</summary>
    public bool ShowExpertHint => ShowEmpty && string.IsNullOrWhiteSpace(SearchText) && !CanShowSystemApps;

    // ---- App names and icons (companion) ----

    /// <summary>The companion can't help here (build without it): say that the list shows package names for now.</summary>
    public bool ShowNamesHint => IsLoaded && Device?.Feature(Features.AppLabels).IsEnabled != true;

    [ObservableProperty]
    public partial bool IsLoadingLabels { get; private set; }

    /// <summary>"The helper app was installed": said once, so nothing lands on the phone unnoticed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompanionMessage))]
    public partial string? CompanionMessage { get; private set; }

    public bool HasCompanionMessage => CompanionMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompanionError))]
    public partial UserError? CompanionError { get; private set; }

    public bool HasCompanionError => CompanionError is not null;

    public string CountText => string.Format(CultureInfo.CurrentCulture, Formats.AppsCount, Items.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial AppItemViewModel? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    public bool ShowSelectHint => ShowList && !HasSelection;

    // ---- Actions on the selected app ----

    public bool CanDisable => Selected is { App.IsEnabled: true } && ActionFeature(Features.AppDisable);

    public bool CanEnable => Selected is { App.IsEnabled: false, App.IsRemoved: false } && ActionFeature(Features.AppDisable);

    public bool CanUninstall => Selected is { App.IsSystem: false } && ActionFeature(Features.AppUninstall);

    public bool CanRemoveSystem => Selected is { App.IsSystem: true, App.IsRemoved: false } && ActionFeature(Features.SystemAppRemove);

    public bool CanRestore => Selected is { App.IsRemoved: true } && ActionFeature(Features.SystemAppRestore);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingAction), nameof(ConfirmationText), nameof(ConfirmLabel), nameof(ShowKeepData), nameof(IsDestructive))]
    public partial AppAction? PendingAction { get; private set; }

    public bool HasPendingAction => PendingAction is not null;

    public string ConfirmationText => (PendingAction, Selected) switch
    {
        (AppAction.Disable, { App.IsSystem: true } app) => Format(Formats.AppConfirmDisableSystem, app.Name),
        (AppAction.Disable, { } app) => Format(Formats.AppConfirmDisable, app.Name),
        (AppAction.Uninstall, { } app) => Format(Formats.AppConfirmUninstall, app.Name),
        (AppAction.RemoveSystem, { } app) => Format(Formats.AppConfirmRemoveSystem, app.Name),
        _ => "",
    };

    public string ConfirmLabel => PendingAction switch
    {
        AppAction.Disable => Strings.AppActionDisable,
        AppAction.Uninstall => Strings.AppActionUninstall,
        AppAction.RemoveSystem => Strings.AppActionRemoveSystem,
        _ => "",
    };

    public bool ShowKeepData => PendingAction == AppAction.Uninstall;

    /// <summary>Uninstall and remove can't be undone from here: the confirm button turns red.</summary>
    public bool IsDestructive => PendingAction is AppAction.Uninstall or AppAction.RemoveSystem;

    [ObservableProperty]
    public partial bool KeepData { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsActionRunning { get; private set; }

    public bool CanAct => !IsActionRunning && !IsTransferring;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionMessage))]
    public partial string? ActionMessage { get; private set; }

    public bool HasActionMessage => ActionMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    public partial UserError? ActionError { get; private set; }

    public bool HasActionError => ActionError is not null;

    // ---- Install and export (one transfer at a time, shown above the list) ----

    public bool CanInstall => IsAvailable && ActionFeature(Features.AppInstall);

    public bool CanExport => Selected is { App.IsRemoved: false } && ActionFeature(Features.AppExport);

    /// <summary>Apps in several parts are saved as one .apks zip.</summary>
    public bool ExportsBundle => Selected is { App.Splits.Count: > 1 };

    /// <summary>"com.example-1.2.3.apk": package and version, so several exports don't overwrite each other.</summary>
    public string SuggestedExportName => Selected is { } item
        ? $"{item.App.PackageName}{(item.App.VersionName is { } v ? "-" + SafeFileName(v) : "")}.{(ExportsBundle ? "apks" : "apk")}"
        : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsTransferring { get; private set; }

    [ObservableProperty]
    public partial string? TransferText { get; private set; }

    /// <summary>0..100 while bytes move; null while the device works on its own (installing).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferValue), nameof(IsTransferIndeterminate))]
    public partial double? TransferPercent { get; private set; }

    public double TransferValue => TransferPercent ?? 0;

    public bool IsTransferIndeterminate => TransferPercent is null;

    [ObservableProperty]
    public partial bool CanCancelTransfer { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferMessage))]
    public partial string? TransferMessage { get; private set; }

    public bool HasTransferMessage => TransferMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferError))]
    public partial UserError? TransferError { get; private set; }

    public bool HasTransferError => TransferError is not null;

    [RelayCommand]
    private void CancelTransfer() => _transferCancel?.Cancel();

    /// <summary>
    /// Installs the dropped or picked files as one app. Checks first what can be checked on the PC (file types, one app
    /// only, split support), so the user gets a clear sentence instead of a pm error.
    /// </summary>
    public async Task InstallAsync(IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (Device is not { } device || !CanInstall || !CanAct || files.Count == 0)
        {
            return;
        }

        TransferMessage = null;
        TransferError = null;
        if (files.FirstOrDefault(f => ApkFiles.Classify(f) == ApkFileKind.Unsupported) is { } other)
        {
            TransferError = new UserError(Strings.AppInstallFailed, Format(Formats.AppInstallNotAppFile, Path.GetFileName(other)), null);
            return;
        }

        var bundles = files.Count(f => ApkFiles.Classify(f) == ApkFileKind.Bundle);
        if (bundles > 1 || (bundles == 1 && files.Count > 1))
        {
            TransferError = new UserError(Strings.AppInstallFailed, Strings.AppInstallOneApp, null);
            return;
        }

        if ((files.Count > 1 || bundles == 1) && device.Feature(Features.AppInstallSplit) is { IsEnabled: false } split)
        {
            TransferError = new UserError(Strings.AppInstallFailed, split.Reason, null);
            return;
        }

        var before = _list?.Packages.ToDictionary(p => p.PackageName, p => p.LastUpdateTime, StringComparer.Ordinal);
        await TransferAsync(exporting: false, async (progress, token) =>
        {
            await _transfer.InstallAsync(device.Serial, files, progress, token).ConfigureAwait(true);
            await LoadAsync().ConfigureAwait(true);

            // Show what was installed: the package that is new or got a new update time.
            var changed = _list?.Packages
                .Where(p => before is null || !before.TryGetValue(p.PackageName, out var time) || time != p.LastUpdateTime)
                .OrderByDescending(p => p.LastUpdateTime)
                .FirstOrDefault();
            var name = Path.GetFileName(files[0]);
            if (changed is not null)
            {
                if (Items.All(i => i.App.PackageName != changed.PackageName) && !string.IsNullOrEmpty(SearchText))
                {
                    SearchText = null;
                }

                Selected = Items.FirstOrDefault(i => i.App.PackageName == changed.PackageName) ?? Selected;
                name = KnownApps.NameOf(changed.PackageName) ?? changed.PackageName;
            }

            TransferMessage = Format(Formats.AppInstalled, name);
        }, InstallError).ConfigureAwait(true);
    }

    /// <summary>Saves the selected app to <paramref name="path"/> (chosen in the save dialog).</summary>
    public async Task ExportAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Device is not { } device || Selected is not { } item || !CanExport || !CanAct)
        {
            return;
        }

        TransferMessage = null;
        TransferError = null;
        await TransferAsync(exporting: true, async (progress, token) =>
        {
            await _transfer.ExportAsync(device.Serial, item.App, path, progress, token).ConfigureAwait(true);
            TransferMessage = Format(Formats.AppExported, path);
        }, ex => UserError.From(Strings.AppExportFailed, ex, CommandsText)).ConfigureAwait(true);
    }

    private async Task TransferAsync(bool exporting, Func<IProgress<AppTransferProgress>, CancellationToken, Task> work, Func<Exception, UserError> error)
    {
        using var cancel = new CancellationTokenSource();
        _transferCancel = cancel;
        _exporting = exporting;
        IsTransferring = true;
        OnTransferProgress(new AppTransferProgress(AppTransferStage.Copying, 0));
        try
        {
            // Created on the UI thread: reports arrive there.
            await work(new Progress<AppTransferProgress>(OnTransferProgress), cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            TransferError = error(ex);
        }
        finally
        {
            _transferCancel = null;
            IsTransferring = false;
            CanCancelTransfer = false;
            TransferPercent = null;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    private void OnTransferProgress(AppTransferProgress progress)
    {
        if (!IsTransferring)
        {
            return;
        }

        TransferText = progress.Stage switch
        {
            AppTransferStage.Installing => Strings.AppTransferInstalling,
            AppTransferStage.CopyingData => Strings.AppTransferCopyingData,
            _ when _exporting => Strings.AppTransferExporting,
            _ => Strings.AppTransferCopying,
        };
        TransferPercent = progress.Fraction * 100;

        // Once pm runs, stopping helps nobody (see AppTransfer).
        CanCancelTransfer = progress.Stage != AppTransferStage.Installing;
    }

    private UserError InstallError(Exception ex)
    {
        var error = UserError.From(Strings.AppInstallFailed, ex, CommandsText);
        var hint = ex switch
        {
            AppOperationException failure => InstallHint(ApkFiles.Classify(new PmResult(false, failure.FailureCode, failure.Message))),
            InvalidDataException => Strings.AppInstallHintInvalidFile,
            _ => null,
        };
        return hint is null ? error : error with { Hint = hint };
    }

    internal static string? InstallHint(InstallProblem problem) => problem switch
    {
        InstallProblem.Downgrade => Strings.AppInstallHintDowngrade,
        InstallProblem.SignatureMismatch => Strings.AppInstallHintSignature,
        InstallProblem.InsufficientStorage => Strings.AppInstallHintStorage,
        InstallProblem.AndroidTooOld => Strings.AppInstallHintAndroidTooOld,
        InstallProblem.AppTooOld => Strings.AppInstallHintAppTooOld,
        InstallProblem.WrongProcessor => Strings.AppInstallHintProcessor,
        InstallProblem.Blocked => Strings.AppInstallHintBlocked,
        InstallProblem.InvalidFile => Strings.AppInstallHintInvalidFile,
        InstallProblem.MissingSplit => Strings.AppInstallHintMissingSplit,
        _ => null,
    };

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. value.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c)]);
    }

    /// <summary>"Show details": the commands sent to this device.</summary>
    public string CommandsText => Device is null ? "" : CommandLogText.Format(_log.GetEntries(Device.Serial), 40);

    public override void OnNavigatedTo() => Sync(forceLoad: false);

    /// <summary>A note about an app from the storage page only belongs to that visit.</summary>
    public override void OnNavigatedFrom() => PageNote = null;

    private string? _pendingApp;

    /// <summary>A note at the top of the page, e.g. why an app from the storage page isn't in the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPageNote))]
    public partial string? PageNote { get; private set; }

    public bool HasPageNote => PageNote is not null;

    /// <summary>
    /// From the storage page: selects this app. Call after navigating here; while the list is still loading, the
    /// load selects it.
    /// </summary>
    public void ShowApp(string packageName)
    {
        ArgumentNullException.ThrowIfNull(packageName);
        _pendingApp = packageName;
        PageNote = null;
        if (_list is not null && _loadedSerial == Device?.Serial)
        {
            RevealPendingApp();
        }
    }

    private void RevealPendingApp()
    {
        var package = _pendingApp;
        _pendingApp = null;
        if (package is null || _list is not { } list)
        {
            return;
        }

        var app = list.Packages.FirstOrDefault(p => p.PackageName == package);
        var name = _labels?.GetValueOrDefault(package) ?? package;
        if (app is null)
        {
            PageNote = Format(Formats.AppsNotInstalledAnymore, name);
            return;
        }

        if (app.IsSystem && !ShowSystemApps)
        {
            if (!CanShowSystemApps)
            {
                PageNote = Format(Formats.AppsSystemAppHidden, name);
                return;
            }

            ShowSystemApps = true;
        }

        SearchText = null;
        Rebuild(package);
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private void AskDisable() => Ask(AppAction.Disable);

    [RelayCommand]
    private void AskUninstall() => Ask(AppAction.Uninstall);

    [RelayCommand]
    private void AskRemoveSystem() => Ask(AppAction.RemoveSystem);

    [RelayCommand]
    private void CancelAction() => PendingAction = null;

    /// <summary>Enabling is harmless and undoes a disable, so it runs without asking.</summary>
    [RelayCommand]
    private Task EnableAsync() => RunActionAsync(null);

    [RelayCommand]
    private Task RestoreAsync() => RunActionAsync(AppAction.Restore);

    [RelayCommand]
    private Task ConfirmActionAsync() => RunActionAsync(PendingAction);

    private void Ask(AppAction action)
    {
        KeepData = false;
        ActionMessage = null;
        ActionError = null;
        PendingAction = action;
    }

    private async Task RunActionAsync(AppAction? action)
    {
        if (Selected is not { } item || _list is not { } list || Device is not { } device || IsActionRunning)
        {
            return;
        }

        var name = item.Name;
        PendingAction = null;
        ActionMessage = null;
        ActionError = null;
        IsActionRunning = true;
        try
        {
            switch (action)
            {
                case null:
                    await _apps.SetEnabledAsync(device.Serial, list.UserId, item.App.PackageName, enabled: true, CancellationToken.None).ConfigureAwait(true);
                    ActionMessage = Format(Formats.AppEnabled, name);
                    break;
                case AppAction.Disable:
                    await _apps.SetEnabledAsync(device.Serial, list.UserId, item.App.PackageName, enabled: false, CancellationToken.None).ConfigureAwait(true);
                    ActionMessage = Format(Formats.AppDisabled, name);
                    break;
                case AppAction.Restore:
                    await _apps.RestoreAsync(device.Serial, list.UserId, item.App.PackageName, CancellationToken.None).ConfigureAwait(true);
                    ActionMessage = Format(Formats.AppRestored, name);
                    break;
                default:
                    await _apps.UninstallAsync(device.Serial, list.UserId, item.App, KeepData, CancellationToken.None).ConfigureAwait(true);
                    ActionMessage = Format(Formats.AppRemoved, name);
                    break;
            }

            await LoadAsync(keepSelection: item.App.PackageName).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var message = action switch
            {
                null => Strings.AppEnableFailed,
                AppAction.Disable => Strings.AppDisableFailed,
                AppAction.Restore => Strings.AppRestoreFailed,
                _ => Strings.AppRemoveFailed,
            };
            var error = UserError.From(message, ex, CommandsText);
            ActionError = ex is AppOperationException failure && HintFor(failure) is { } hint ? error with { Hint = hint } : error;
        }
        finally
        {
            IsActionRunning = false;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    /// <summary>The usual reasons pm refuses, in plain words. Null → the generic cause hint (cable, unlock …).</summary>
    internal static string? HintFor(AppOperationException failure)
    {
        var code = failure.FailureCode ?? "";
        var text = failure.Message;
        if (code.Contains("DEVICE_POLICY", StringComparison.Ordinal) || code.Contains("OWNER_BLOCKED", StringComparison.Ordinal)
            || code.Contains("USER_RESTRICTED", StringComparison.Ordinal))
        {
            return Strings.AppHintDevicePolicy;
        }

        if (text.Contains("Unknown package", StringComparison.OrdinalIgnoreCase) || text.Contains("doesn't exist", StringComparison.OrdinalIgnoreCase) || code == "DELETE_FAILED_INTERNAL_ERROR" && text.Contains("not installed", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.AppHintGone;
        }

        if (text.Contains("Cannot disable", StringComparison.OrdinalIgnoreCase) || text.Contains("cannot change component state", StringComparison.OrdinalIgnoreCase)
            || text.Contains("protected", StringComparison.OrdinalIgnoreCase) || code == "DELETE_FAILED_INTERNAL_ERROR")
        {
            return Strings.AppHintProtected;
        }

        return null;
    }

    private bool ActionFeature(Capability capability) => Device?.Feature(capability).IsEnabled == true;

    private static string Format(CompositeFormat format, string name) => string.Format(CultureInfo.CurrentCulture, format, name);

    // ---- Loading and following the selected device ----

    private async Task LoadAsync(string? keepSelection = null)
    {
        if (Device is not { } device || IsUnavailable)
        {
            return;
        }

        _load?.Cancel();
        _load?.Dispose();
        _load = new CancellationTokenSource();
        var token = _load.Token;
        keepSelection ??= Selected?.App.PackageName;
        IsLoading = true;
        Error = null;
        try
        {
            _list = await _apps.GetPackagesAsync(device.Serial, token).ConfigureAwait(true);
            _loadedSerial = device.Serial;
            Rebuild(keepSelection);
            RevealPendingApp();
            _ = EnrichAsync(device.Serial);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.AppsLoadFailed, ex, CommandsText);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    private void Rebuild(string? keepSelection = null)
    {
        keepSelection ??= Selected?.App.PackageName;
        Items.Clear();
        if (_list is { } list)
        {
            var search = SearchText?.Trim();
            var showSystem = ShowSystemApps && CanShowSystemApps;
            foreach (var item in list.Packages
                         .Where(p => showSystem || !p.IsSystem)
                         .Select(p => new AppItemViewModel(p, _labels?.GetValueOrDefault(p.PackageName), _icons.GetValueOrDefault(p.PackageName)))
                         .Where(i => string.IsNullOrEmpty(search) || i.Matches(search))
                         .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Items.Add(item);
            }
        }

        Selected = keepSelection is null ? null : Items.FirstOrDefault(i => i.App.PackageName == keepSelection);
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowExpertHint));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowSelectHint));
        OnPropertyChanged(nameof(ShowNamesHint));
    }

    /// <summary>
    /// Names first (fast; the list re-sorts by them), then icons in the background. Icons are fetched again only when
    /// apps without one showed up (e.g. after an install). Failures leave the package names and say why.
    /// </summary>
    private async Task EnrichAsync(string serial)
    {
        if (Device is not { } device || device.Serial != serial || !device.Feature(Features.AppLabels).IsEnabled)
        {
            return;
        }

        _enrich?.Cancel();
        _enrich?.Dispose();
        _enrich = new CancellationTokenSource();
        var token = _enrich.Token;
        IsLoadingLabels = _labels is null;
        CompanionError = null;
        try
        {
            var setup = await _companion.EnsureAsync(serial, token).ConfigureAwait(true);
            CompanionMessage = setup switch
            {
                CompanionSetup.Installed => Strings.AppsCompanionInstalled,
                CompanionSetup.Updated => Strings.AppsCompanionUpdated,
                _ => CompanionMessage,
            };

            var labels = await _companion.GetAppsAsync(serial, null, token).ConfigureAwait(true);
            if (Device?.Serial != serial)
            {
                return;
            }

            _labels = labels.GroupBy(a => a.PackageName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);
            Rebuild();
            IsLoadingLabels = false;

            if (_list?.Packages.Any(p => !p.IsRemoved && !_icons.ContainsKey(p.PackageName)) != true)
            {
                return;
            }

            var withIcons = await _companion.GetAppsAsync(serial, IconSize, token).ConfigureAwait(true);
            var decoded = await Task.Run(() => DecodeIcons(withIcons), token).ConfigureAwait(true);
            if (Device?.Serial != serial)
            {
                foreach (var bitmap in decoded.Values)
                {
                    bitmap.Dispose();
                }

                return;
            }

            foreach (var (package, bitmap) in decoded)
            {
                if (_icons.Remove(package, out var old))
                {
                    old.Dispose();
                }

                _icons[package] = bitmap;
            }

            foreach (var item in Items)
            {
                item.Icon = _icons.GetValueOrDefault(item.App.PackageName);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page; the list itself keeps working with package names.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var error = UserError.From(Strings.AppsCompanionFailed, ex, CommandsText);
            CompanionError = ex is AppOperationException failure && InstallHint(ApkFiles.Classify(new PmResult(false, failure.FailureCode, failure.Message))) is { } hint
                ? error with { Hint = hint }
                : error;
        }
        finally
        {
            IsLoadingLabels = false;
            OnPropertyChanged(nameof(CommandsText));
        }
    }

    private static Dictionary<string, Bitmap> DecodeIcons(IReadOnlyList<DroidDeviceStudio.Core.Companion.CompanionApp> apps)
    {
        var icons = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        foreach (var app in apps)
        {
            if (app.IconPng is not { } png || icons.ContainsKey(app.PackageName))
            {
                continue;
            }

            try
            {
                using var stream = new MemoryStream(png);
                icons[app.PackageName] = new Bitmap(stream);
            }
#pragma warning disable CA1031 // A broken icon just stays empty.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        return icons;
    }

    private void ClearCompanionData()
    {
        _enrich?.Cancel();
        _labels = null;
        foreach (var bitmap in _icons.Values)
        {
            bitmap.Dispose();
        }

        _icons.Clear();
        CompanionMessage = null;
        CompanionError = null;
        IsLoadingLabels = false;
    }

    partial void OnSearchTextChanged(string? value) => Rebuild();

    partial void OnShowSystemAppsChanged(bool value) => Rebuild();

    partial void OnSelectedChanged(AppItemViewModel? value)
    {
        PendingAction = null;
        OnPropertyChanged(nameof(CanDisable));
        OnPropertyChanged(nameof(CanEnable));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(CanRemoveSystem));
        OnPropertyChanged(nameof(CanRestore));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(ExportsBundle));
        OnPropertyChanged(nameof(ShowSelectHint));
    }

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Sync(forceLoad: false);
        }
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Snapshot changes (ready, restarting …) and the expert mode toggle ("" = everything).
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            Sync(forceLoad: false);
        }
    }

    private void Sync(bool forceLoad)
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

        // Another device: its list, not the old one.
        if (Device?.Serial != _loadedSerial)
        {
            _load?.Cancel();
            _list = null;
            _loadedSerial = null;
            Selected = null;
            Error = null;
            ActionMessage = null;
            ActionError = null;
            TransferMessage = null;
            TransferError = null;
            PageNote = null;
            ClearCompanionData();
            Rebuild();
        }

        if (!CanShowSystemApps)
        {
            ShowSystemApps = false;
        }

        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanShowSystemApps));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(IsLoaded));
        OnSelectedChanged(Selected);

        if (IsAvailable && (forceLoad || _list is null) && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _load?.Cancel();
        _load?.Dispose();
        ClearCompanionData();
        _enrich?.Dispose();
    }
}

/// <summary>One app in the list and the detail pane.</summary>
public sealed partial class AppItemViewModel(AppPackage app, string? label = null, Bitmap? icon = null) : ViewModelBase
{
    private const string Dash = "–";

    public AppPackage App { get; } = app;

    /// <summary>The label from the companion; without it a known brand name, else the package name.</summary>
    public string Name { get; } = label ?? KnownApps.NameOf(app.PackageName) ?? app.PackageName;

    /// <summary>Launcher icon from the companion; null until loaded (or without companion).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    public partial Bitmap? Icon { get; set; } = icon;

    public bool HasIcon => Icon is not null;

    public bool HasKnownName => Name != App.PackageName;

    /// <summary>List line under the name: "Version 21.47 · 186 MB" or the state when it isn't active.</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (HasKnownName)
            {
                parts.Add(App.PackageName);
            }
            else if (App.VersionName is { } version)
            {
                parts.Add(version);
            }

            if (!App.IsEnabled)
            {
                parts.Add(StateText);
            }

            return string.Join(" · ", parts);
        }
    }

    public string AccessibleName => string.Format(CultureInfo.CurrentCulture, Formats.AppsAccessible, Name, StateText);

    public string StateText => App.IsRemoved ? Strings.AppStateRemoved : App.IsDormant ? Strings.AppStateDormant : App.IsEnabled ? Strings.AppStateEnabled : Strings.AppStateDisabled;

    public bool IsInactive => !App.IsEnabled;

    public bool IsDormant => App.IsDormant;

    public bool IsRemoved => App.IsRemoved;

    public string KindText => App switch
    {
        { IsUpdatedSystem: true } => Strings.AppKindUpdatedSystem,
        { IsSystem: true } => Strings.AppKindSystem,
        _ => Strings.AppKindUser,
    };

    public string VersionText => App.VersionName ?? Dash;

    public string SourceText => App.InstallerPackageName switch
    {
        "com.android.vending" => Strings.AppSourcePlayStore,
        "com.sec.android.app.samsungapps" => Strings.AppSourceGalaxyStore,
        null when App.IsSystem => Strings.AppSourcePreinstalled,
        null => Strings.AppSourceUnknown,
        var other => KnownApps.NameOf(other) ?? other,
    };

    /// <summary>Preinstalled apps carry the build's placeholder date (Samsung: 2022-01-01), not a real install date.</summary>
    public bool HasInstalled => !App.IsSystem && App.FirstInstallTime is not null;

    public string InstalledText => App.FirstInstallTime?.ToString("d", CultureInfo.CurrentCulture) ?? Dash;

    public bool HasUpdated => App.LastUpdateTime is not null && (!App.IsSystem || App.IsUpdatedSystem);

    public string UpdatedText => App.LastUpdateTime?.ToString("d", CultureInfo.CurrentCulture) ?? Dash;

    public bool HasSizes => App.AppBytes is not null;

    public string SizeText => App.AppBytes is { } b ? Formats.Bytes(b) : Dash;

    public string DataText => App.DataBytes is { } b ? Formats.Bytes(b) : Dash;

    public string CacheText => App.CacheBytes is { } b ? Formats.Bytes(b) : Dash;

    internal bool Matches(string search)
        => Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
           || App.PackageName.Contains(search, StringComparison.OrdinalIgnoreCase);
}
