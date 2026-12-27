using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Debloat;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>One choice in the "Ready-made lists" tab. The manufacturer choice has no list of its own (the brand picker decides).</summary>
public sealed record DebloatChoice(string Title, string Description, DebloatList? List)
{
    public bool IsManufacturer => List is null;
}

/// <summary>
/// Remove bloatware: ready-made lists from the package catalog, any app picked by hand, and restoring what was
/// removed or disabled (read from the device, so it also finds what other tools removed). Many apps at once, one by
/// one with progress; a failure never stops the rest. Follows the selected device like the apps page.
/// </summary>
public sealed partial class DebloatPageViewModel : PageViewModel, IDisposable
{
    public const int ListsTab = 0;
    public const int ChooseTab = 1;
    public const int RestoreTab = 2;

    private readonly IAppService _apps;
    private readonly IDebloatService _debloat;
    private readonly ICommandLog _log;

    private AppList? _list;
    private string? _loadedSerial;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _run;
    private DeviceItemViewModel? _watched;
    private List<DebloatItemViewModel> _chooseAll = [];
    private List<DebloatItemViewModel> _restoreAll = [];

    public DebloatPageViewModel(DevicesViewModel devices, IAppService apps, IDebloatService debloat, ICommandLog log)
    {
        Devices = devices;
        _apps = apps;
        _debloat = debloat;
        _log = log;
        Choices =
        [
            new(Strings.DebloatListGoogle, Strings.DebloatListGoogleDescription, DebloatCatalog.GetList("google")),
            new(Strings.DebloatListSystem, Strings.DebloatListSystemDescription, DebloatCatalog.GetList("system")),
            new(Strings.DebloatListThirdParty, Strings.DebloatListThirdPartyDescription, DebloatCatalog.GetList("thirdparty")),
            new(Strings.DebloatListManufacturer, Strings.DebloatListManufacturerDescription, null),
        ];
        Brands = [.. DebloatCatalog.Lists.Where(l => l.Kind == DebloatListKind.Manufacturer)];
        SelectedBrand = Brands[0];
        SelectedChoice = Choices[0];
        devices.PropertyChanged += OnDevicesChanged;
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability (capability catalog) ----

    /// <summary>Null when the page can be used; else the sentence why not.</summary>
    public string? UnavailableText => Device is null
        ? Strings.DebloatNeedDevice
        : Device.Feature(Features.Debloat) is { IsEnabled: false } state ? state.Reason ?? Strings.DebloatNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    // ---- Loading ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowContent))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool ShowContent => _list is not null && !HasError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartLabel), nameof(SelectedText))]
    public partial int SelectedTab { get; set; }

    // ---- Tab 1: ready-made lists ----

    public IReadOnlyList<DebloatChoice> Choices { get; }

    public IReadOnlyList<DebloatList> Brands { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrandPickerVisible))]
    public partial DebloatChoice SelectedChoice { get; set; }

    [ObservableProperty]
    public partial DebloatList SelectedBrand { get; set; }

    public bool IsBrandPickerVisible => SelectedChoice.IsManufacturer;

    /// <summary>The list's packages that are on the device: recommended ones ticked, optional ones for the user to tick.</summary>
    public ObservableCollection<DebloatItemViewModel> ListItems { get; } = [];

    public string ListSummaryText => string.Format(CultureInfo.CurrentCulture, Formats.DebloatListOnDevice, ListItems.Count, CurrentList.Packages.Count);

    public bool IsListEmpty => ShowContent && ListItems.Count == 0;

    public bool HasListItems => ListItems.Count > 0;

    private DebloatList CurrentList => SelectedChoice.List ?? SelectedBrand;

    [RelayCommand]
    private void SelectRecommended()
    {
        foreach (var item in ListItems)
        {
            item.IsChecked = item.IsRecommended;
        }
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var item in CurrentItems)
        {
            item.IsChecked = false;
        }
    }

    partial void OnSelectedChoiceChanged(DebloatChoice value) => BuildListItems();

    partial void OnSelectedBrandChanged(DebloatList value) => BuildListItems();

    // ---- Tab 2: choose yourself; tab 3: restore ----

    public ObservableCollection<DebloatItemViewModel> ChooseItems { get; } = [];

    public ObservableCollection<DebloatItemViewModel> RestoreItems { get; } = [];

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    public partial bool ShowOnlyKnown { get; set; }

    public bool IsChooseEmpty => ShowContent && ChooseItems.Count == 0;

    public bool HasChooseItems => ChooseItems.Count > 0;

    public bool IsRestoreEmpty => ShowContent && RestoreItems.Count == 0;

    public bool HasRestoreItems => RestoreItems.Count > 0;

    /// <summary>Empty because of the search, or nothing was ever removed.</summary>
    public string RestoreEmptyText => !string.IsNullOrWhiteSpace(SearchText) && _restoreAll.Count > 0 ? Strings.DebloatNoMatch : Strings.DebloatRestoreNone;

    partial void OnSearchTextChanged(string? value) => ApplyFilter();

    partial void OnShowOnlyKnownChanged(bool value) => ApplyFilter();

    // ---- Selection and start ----

    private IEnumerable<DebloatItemViewModel> CurrentItems => SelectedTab switch
    {
        ListsTab => ListItems,
        ChooseTab => _chooseAll,
        _ => _restoreAll,
    };

    private List<DebloatItemViewModel> Checked => [.. CurrentItems.Where(i => i.IsChecked)];

    public string SelectedText => string.Format(CultureInfo.CurrentCulture, Formats.DebloatSelected, Checked.Count);

    public string StartLabel => SelectedTab == RestoreTab ? Strings.DebloatStartRestore : Strings.DebloatStartRemove;

    public bool CanStart => !IsRunning && !HasPendingRemove && Checked.Count > 0;

    /// <summary>The ticked apps waiting for "Remove" in the confirmation card. Null: no confirmation open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingRemove), nameof(ConfirmText), nameof(ConfirmRiskyText), nameof(HasConfirmRisky),
        nameof(ConfirmUserAppsText), nameof(HasConfirmUserApps), nameof(CanStart))]
    public partial IReadOnlyList<DebloatItemViewModel>? PendingRemove { get; private set; }

    public bool HasPendingRemove => PendingRemove is not null;

    public string ConfirmText => PendingRemove is { } items
        ? string.Format(CultureInfo.CurrentCulture, Formats.DebloatConfirm, items.Count, Device?.Title ?? "")
        : "";

    /// <summary>Risky packages picked by hand: named, so nobody loses the keyboard by accident.</summary>
    public string ConfirmRiskyText => PendingRemove?.Where(i => i.IsRisky).Select(i => i.Name).ToList() is { Count: > 0 } risky
        ? string.Format(CultureInfo.CurrentCulture, Formats.DebloatConfirmRisky, risky.Count, string.Join(", ", risky))
        : "";

    public bool HasConfirmRisky => ConfirmRiskyText.Length > 0;

    /// <summary>Apps the user installed can't come back from the restore tab: say so.</summary>
    public string ConfirmUserAppsText => PendingRemove?.Where(i => !i.App.IsSystem).Select(i => i.Name).ToList() is { Count: > 0 } user
        ? string.Format(CultureInfo.CurrentCulture, Formats.DebloatConfirmUserApps, user.Count, string.Join(", ", user))
        : "";

    public bool HasConfirmUserApps => ConfirmUserAppsText.Length > 0;

    [RelayCommand]
    private async Task StartAsync()
    {
        if (!CanStart)
        {
            return;
        }

        Summary = null;
        Failures.Clear();
        OnPropertyChanged(nameof(HasFailures));
        if (SelectedTab == RestoreTab)
        {
            // Restoring undoes a remove and harms nothing: no question.
            await RunAsync(Checked, restore: true).ConfigureAwait(true);
        }
        else
        {
            PendingRemove = Checked;
        }
    }

    [RelayCommand]
    private void CancelRemove() => PendingRemove = null;

    [RelayCommand]
    private Task ConfirmRemoveAsync()
    {
        if (PendingRemove is not { } items)
        {
            return Task.CompletedTask;
        }

        PendingRemove = null;
        return RunAsync(items, restore: false);
    }

    // ---- Running ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(ProgressValue))]
    public partial int ProgressDone { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(ProgressValue))]
    public partial int ProgressTotal { get; private set; }

    public string ProgressText => string.Format(CultureInfo.CurrentCulture, Formats.DebloatProgress, ProgressDone, ProgressTotal);

    public double ProgressValue => ProgressTotal == 0 ? 0 : 100.0 * ProgressDone / ProgressTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    public partial string? Summary { get; private set; }

    public bool HasSummary => Summary is not null;

    /// <summary>The apps that didn't work, each with the reason in plain words.</summary>
    public ObservableCollection<DebloatFailureViewModel> Failures { get; } = [];

    public bool HasFailures => Failures.Count > 0;

    [RelayCommand]
    private void CancelRun() => _run?.Cancel();

    private async Task RunAsync(IReadOnlyList<DebloatItemViewModel> items, bool restore)
    {
        if (Device is not { } device || _list is not { } list || IsRunning || items.Count == 0)
        {
            return;
        }

        using var cancel = new CancellationTokenSource();
        _run = cancel;
        IsRunning = true;
        ProgressDone = 0;
        ProgressTotal = items.Count;
        Summary = null;
        Failures.Clear();
        var byPackage = items.ToDictionary(i => i.App.PackageName, StringComparer.Ordinal);
        var serial = device.Serial;
        var userId = list.UserId;

        // Created on the UI thread: reports arrive there.
        var progress = new Progress<PackageResult>(result =>
        {
            ProgressDone++;
            if (result.Outcome == PackageOutcome.Failed && byPackage.TryGetValue(result.Package, out var item))
            {
                Failures.Add(new DebloatFailureViewModel(item.Name, item.App.PackageName, FailureText(result.Error, restore)));
            }
        });

        try
        {
            var summary = await DebloatBatch.RunAsync([.. byPackage.Keys], (package, token) => restore
                ? _debloat.RestoreAsync(serial, userId, byPackage[package].App, token)
                : _debloat.RemoveAsync(serial, userId, byPackage[package].App, token), progress, cancel.Token).ConfigureAwait(true);
            Summary = SummaryText(summary, restore);
        }
        finally
        {
            _run = null;
            IsRunning = false;
            OnPropertyChanged(nameof(HasFailures));
            OnPropertyChanged(nameof(CommandsText));
        }

        await LoadAsync().ConfigureAwait(true);
    }

    internal static string SummaryText(BatchSummary summary, bool restore)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var parts = new List<string>
        {
            string.Format(CultureInfo.CurrentCulture, restore ? Formats.DebloatSummaryRestored : Formats.DebloatSummaryRemoved, summary.Done),
        };
        if (summary.Disabled > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Formats.DebloatSummaryDisabled, summary.Disabled));
        }

        if (summary.Skipped > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Formats.DebloatSummarySkipped, summary.Skipped));
        }

        if (summary.Failed > 0)
        {
            parts.Add(string.Format(CultureInfo.CurrentCulture, Formats.DebloatSummaryFailed, summary.Failed));
        }

        if (summary.Cancelled)
        {
            parts.Add(Strings.DebloatSummaryCancelled);
        }

        return string.Join(" ", parts);
    }

    /// <summary>pm's usual refusals in plain words (the apps page's hints); else the general one.</summary>
    private static string FailureText(Exception? error, bool restore)
        => error is AppOperationException failure && AppsPageViewModel.HintFor(failure) is { } hint
            ? hint
            : restore ? Strings.AppRestoreFailed : Strings.AppRemoveFailed;

    /// <summary>"Show details": the commands sent to this device.</summary>
    public string CommandsText => Device is null ? "" : CommandLogText.Format(_log.GetEntries(Device.Serial), 60);

    // ---- Building the lists ----

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (Device is not { } device || IsUnavailable)
        {
            return;
        }

        _load?.Cancel();
        _load?.Dispose();
        _load = new CancellationTokenSource();
        var token = _load.Token;
        IsLoading = true;
        Error = null;
        try
        {
            var firstLoad = _loadedSerial != device.Serial;
            _list = await _apps.GetPackagesAsync(device.Serial, token).ConfigureAwait(true);
            _loadedSerial = device.Serial;
            if (firstLoad)
            {
                SelectBrandOf(device);
            }

            BuildAll();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.DebloatLoadFailed, ex, CommandsText);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(ShowContent));
            OnPropertyChanged(nameof(CommandsText));
            NotifyLists();
        }
    }

    /// <summary>The manufacturer list starts at the device's own brand (a Samsung shows the Samsung list).</summary>
    private void SelectBrandOf(DeviceItemViewModel device)
    {
        if (DebloatCatalog.ForBrand(device.Snapshot.Brand, device.Snapshot.Manufacturer) is { } own)
        {
            SelectedBrand = Brands.First(b => b.Id == own.Id);
        }
    }

    /// <summary>On the device and switched on: what can still be removed. Asleep apps count (they wake on use).</summary>
    private static bool IsPresent(AppPackage app) => !app.IsRemoved && app.EnabledState != AppEnabledState.DisabledUser;

    private void BuildAll()
    {
        var keep = _chooseAll.Where(i => i.IsChecked).Select(i => i.App.PackageName).ToHashSet(StringComparer.Ordinal);
        var packages = _list?.Packages ?? [];
        _chooseAll = [.. packages.Where(IsPresent)
            .Select(p => new DebloatItemViewModel(p, OnItemChanged, keep.Contains(p.PackageName)))
            .OrderBy(i => i.Info is null)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];
        _restoreAll = [.. packages.Where(p => !IsPresent(p))
            .Select(p => new DebloatItemViewModel(p, OnItemChanged))
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];
        BuildListItems();
        ApplyFilter();
    }

    /// <summary>Recommended packages start ticked, optional ones don't. A new list or device starts fresh.</summary>
    private void BuildListItems()
    {
        ListItems.Clear();
        if (_list is { } list)
        {
            var present = list.Packages.Where(IsPresent).ToDictionary(p => p.PackageName, StringComparer.Ordinal);
            foreach (var package in CurrentList.Packages)
            {
                if (present.TryGetValue(package.Id, out var app))
                {
                    ListItems.Add(new DebloatItemViewModel(app, OnItemChanged, package.Risk == PackageRisk.Recommended));
                }
            }
        }

        NotifyLists();
    }

    /// <summary>Matches the package name and the catalog name ("photos" finds Google Photos).</summary>
    private void ApplyFilter()
    {
        var search = SearchText?.Trim();
        Fill(ChooseItems, _chooseAll.Where(i => (!ShowOnlyKnown || i.Info is not null) && (string.IsNullOrEmpty(search) || i.Matches(search))));
        Fill(RestoreItems, _restoreAll.Where(i => string.IsNullOrEmpty(search) || i.Matches(search)));
        NotifyLists();

        static void Fill(ObservableCollection<DebloatItemViewModel> target, IEnumerable<DebloatItemViewModel> items)
        {
            target.Clear();
            foreach (var item in items)
            {
                target.Add(item);
            }
        }
    }

    private void NotifyLists()
    {
        OnPropertyChanged(nameof(ListSummaryText));
        OnPropertyChanged(nameof(IsListEmpty));
        OnPropertyChanged(nameof(HasListItems));
        OnPropertyChanged(nameof(IsChooseEmpty));
        OnPropertyChanged(nameof(HasChooseItems));
        OnPropertyChanged(nameof(IsRestoreEmpty));
        OnPropertyChanged(nameof(HasRestoreItems));
        OnPropertyChanged(nameof(RestoreEmptyText));
        OnItemChanged();
    }

    private void OnItemChanged()
    {
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(CanStart));
    }

    partial void OnSelectedTabChanged(int value) => PendingRemove = null;

    // ---- Following the selected device ----

    public override void OnNavigatedTo() => Sync();

    public override void OnNavigatedFrom() => PendingRemove = null;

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

        // Another device: its apps, not the old ones. A running batch goes on for its own device.
        if (Device?.Serial != _loadedSerial && !IsRunning)
        {
            _load?.Cancel();
            _list = null;
            _loadedSerial = null;
            _chooseAll = [];
            Error = null;
            Summary = null;
            Failures.Clear();
            PendingRemove = null;
            OnPropertyChanged(nameof(HasFailures));
            BuildAll();
        }

        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(ShowContent));

        if (IsAvailable && _list is null && !IsLoading && !IsRunning)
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
        _run?.Cancel();
    }
}

/// <summary>
/// One app row: the name people know (catalog, else a known brand, else the package name), how safe removing it is,
/// and what that means.
/// </summary>
public sealed partial class DebloatItemViewModel : ViewModelBase
{
    private readonly Action? _changed;

    public DebloatItemViewModel(AppPackage app, Action? changed, bool isChecked = false)
    {
        ArgumentNullException.ThrowIfNull(app);
        App = app;
        Info = DebloatCatalog.Find(app.PackageName);
        Name = Info?.Name ?? KnownApps.NameOf(app.PackageName) ?? app.PackageName;
        _changed = changed;
        IsChecked = isChecked;
    }

    public AppPackage App { get; }

    public CatalogPackage? Info { get; }

    public string Name { get; }

    /// <summary>The package name as a second line, only when there is a friendlier name above it.</summary>
    public bool HasKnownName => Name != App.PackageName;

    public string? Note => Info?.Note;

    public bool HasNote => !string.IsNullOrEmpty(Note);

    public bool IsRecommended => Info?.Risk == PackageRisk.Recommended;

    public bool IsRisky => Info?.Risk == PackageRisk.Risky;

    public bool HasRisk => Info is not null;

    public string RiskText => Info?.Risk switch
    {
        PackageRisk.Recommended => Strings.DebloatRiskRecommended,
        PackageRisk.Optional => Strings.DebloatRiskOptional,
        PackageRisk.Risky => Strings.DebloatRiskRisky,
        _ => "",
    };

    /// <summary>"System app" / "Installed by you", plus the state on the restore tab.</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (HasKnownName)
            {
                parts.Add(App.PackageName);
            }

            parts.Add(App.IsSystem ? Strings.AppKindSystem : Strings.AppKindUser);
            if (App.IsRemoved)
            {
                parts.Add(Strings.AppStateRemoved);
            }
            else if (App.EnabledState == AppEnabledState.DisabledUser)
            {
                parts.Add(Strings.AppStateDisabled);
            }

            return string.Join(" · ", parts);
        }
    }

    public string AccessibleName => HasRisk ? $"{Name}, {RiskText}" : Name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => _changed?.Invoke();

    internal bool Matches(string search)
        => Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
           || App.PackageName.Contains(search, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An app the run couldn't handle, and why.</summary>
public sealed record DebloatFailureViewModel(string Name, string PackageName, string Reason);
