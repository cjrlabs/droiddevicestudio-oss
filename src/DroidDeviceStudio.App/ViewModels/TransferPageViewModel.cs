using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// "Transfer": photos, files, apps, contacts and messages from one connected phone to another, over the PC. First
/// compares both phones, then copies only what the target lacks; nothing is deleted or overwritten on either.
/// </summary>
public sealed partial class TransferPageViewModel : PageViewModel, IDisposable
{
    /// <summary>Kept free on the target, so the phone doesn't run completely full.</summary>
    private const long SpaceReserve = 300L * 1024 * 1024;

    private readonly IDeviceTransferService _transfer;
    private readonly ICompanionService _companion;
    private readonly ICommandLog _log;
    private readonly HashSet<DeviceItemViewModel> _watched = [];
    private CancellationTokenSource? _work;

    public TransferPageViewModel(DevicesViewModel devices, IDeviceTransferService transfer, ICompanionService companion, ICommandLog log)
    {
        Devices = devices;
        _transfer = transfer;
        _companion = companion;
        _log = log;
        IncludeContacts = companion.IsAvailable;
        devices.Items.CollectionChanged += OnItemsChanged;
        RefreshDevices();
    }

    public DevicesViewModel Devices { get; }

    // ---- Which phones ----

    /// <summary>The phones that are ready (USB debugging allowed, unlocked once).</summary>
    public ObservableCollection<DeviceItemViewModel> ReadyDevices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(DeviceHint), nameof(HasDeviceHint))]
    public partial DeviceItemViewModel? Source { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(DeviceHint), nameof(HasDeviceHint))]
    public partial DeviceItemViewModel? Target { get; set; }

    partial void OnSourceChanged(DeviceItemViewModel? value) => Plan = null;

    partial void OnTargetChanged(DeviceItemViewModel? value) => Plan = null;

    public bool HasTwoDevices => ReadyDevices.Count >= 2;

    public string? DeviceHint => !HasTwoDevices ? Strings.TransferNeedTwo
        : Source is not null && Source == Target ? Strings.TransferSameDevice
        : null;

    public bool HasDeviceHint => DeviceHint is not null;

    [RelayCommand]
    private void Swap()
    {
        if (IsBusy)
        {
            return;
        }

        (Source, Target) = (Target, Source);
    }

    public override void OnNavigatedTo() => RefreshDevices();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshDevices();

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.IsOk) or nameof(DeviceItemViewModel.Snapshot) or null)
        {
            RefreshDevices();
        }
    }

    /// <summary>Keeps the lists in step with the sidebar; a phone that goes away is taken out of the choice.</summary>
    private void RefreshDevices()
    {
        foreach (var item in Devices.Items.Where(_watched.Add))
        {
            item.PropertyChanged += OnDeviceChanged;
        }

        foreach (var gone in _watched.Where(w => !Devices.Items.Contains(w)).ToList())
        {
            gone.PropertyChanged -= OnDeviceChanged;
            _watched.Remove(gone);
        }

        var ready = Devices.Items.Where(d => d.IsOk).ToList();
        if (!ready.SequenceEqual(ReadyDevices))
        {
            ReadyDevices.Clear();
            foreach (var device in ready)
            {
                ReadyDevices.Add(device);
            }
        }

        if (!IsBusy)
        {
            if (Source is not null && !ready.Contains(Source))
            {
                Source = null;
            }

            if (Target is not null && !ready.Contains(Target))
            {
                Target = null;
            }

            // The phone shown in the sidebar is the usual source; the other one the target.
            Source ??= Devices.Selected is { IsOk: true } selected && selected != Target ? selected : ready.FirstOrDefault(d => d != Target);
            Target ??= ready.FirstOrDefault(d => d != Source);
        }

        OnPropertyChanged(nameof(HasTwoDevices));
        OnPropertyChanged(nameof(DeviceHint));
        OnPropertyChanged(nameof(HasDeviceHint));
        OnPropertyChanged(nameof(CanCheck));
    }

    // ---- What's missing ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan), nameof(MediaText), nameof(OtherText), nameof(AppsText), nameof(ExistingText),
        nameof(HasExisting), nameof(SpaceProblem), nameof(HasSpaceProblem), nameof(CanStart), nameof(StartHint))]
    public partial TransferPlan? Plan { get; private set; }

    public bool HasPlan => Plan is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(CanStart), nameof(IsBusy), nameof(IsIdle))]
    public partial bool IsChecking { get; private set; }

    public bool CanCheck => HasTwoDevices && Source is not null && Target is not null && Source != Target && !IsBusy;

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (!CanCheck || Source is not { } source || Target is not { } target)
        {
            return;
        }

        var work = new CancellationTokenSource();
        _work = work;
        IsChecking = true;
        Plan = null;
        Error = null;
        DismissResult();
        try
        {
            var plan = await _transfer.PlanAsync(source.Serial, target.Serial, work.Token).ConfigureAwait(true);
            if (Source == source && Target == target)
            {
                Plan = plan;
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.TransferCheckFailed, ex, CommandsText);
        }
        finally
        {
            IsChecking = false;
            _work = null;
            work.Dispose();
        }
    }

    public string MediaText => Plan is { } p
        ? string.Format(CultureInfo.CurrentCulture, Formats.TransferMedia, p.Media.Count, Formats.Bytes(p.MediaBytes)) : "";

    public string OtherText => Plan is { } p
        ? string.Format(CultureInfo.CurrentCulture, Formats.TransferOther, p.OtherFiles.Count, Formats.Bytes(p.OtherBytes)) : "";

    public string AppsText => Plan is { } p
        ? string.Format(CultureInfo.CurrentCulture, Formats.TransferApps, p.Apps.Count, p.AppsCurrent) : "";

    public string ExistingText => Plan is { } p
        ? string.Format(CultureInfo.CurrentCulture, Formats.TransferExisting, p.FilesExisting) : "";

    public bool HasExisting => Plan is { FilesExisting: > 0 };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpaceProblem), nameof(HasSpaceProblem), nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeMedia { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpaceProblem), nameof(HasSpaceProblem), nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeOtherFiles { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeApps { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeContacts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(StartHint))]
    public partial bool IncludeMessages { get; set; } = true;

    /// <summary>Contacts need the companion app, which this build doesn't have.</summary>
    public bool CanTransferContacts => _companion.IsAvailable;

    public bool ShowContactsUnavailable => !_companion.IsAvailable;

    private long ChosenBytes => Plan is { } p ? (IncludeMedia ? p.MediaBytes : 0) + (IncludeOtherFiles ? p.OtherBytes : 0) : 0;

    /// <summary>The chosen files don't fit on the target.</summary>
    public string? SpaceProblem => Plan is { TargetFreeBytes: { } free } && ChosenBytes > free - SpaceReserve
        ? string.Format(CultureInfo.CurrentCulture, Formats.TransferSpace, Formats.Bytes(Math.Max(0, free)), Formats.Bytes(ChosenBytes))
        : null;

    public bool HasSpaceProblem => SpaceProblem is not null;

    private bool AnyPart => Plan is { } p && ((IncludeMedia && p.Media.Count > 0) || (IncludeOtherFiles && p.OtherFiles.Count > 0)
        || (IncludeApps && p.Apps.Count > 0) || (IncludeContacts && CanTransferContacts) || IncludeMessages);

    public bool CanStart => HasPlan && !IsBusy && AnyPart && !HasSpaceProblem && Source != Target;

    public string? StartHint => !HasPlan || IsBusy ? null
        : !AnyPart ? Strings.TransferNothingChosen
        : null;

    // ---- Running ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheck), nameof(CanStart), nameof(IsBusy), nameof(IsIdle))]
    public partial bool IsRunning { get; private set; }

    public bool IsBusy => IsRunning || IsChecking;

    public bool IsIdle => !IsBusy;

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
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (!CanStart || Plan is not { } plan)
        {
            return;
        }

        var work = new CancellationTokenSource();
        _work = work;
        IsRunning = true;
        Error = null;
        DismissResult();
        StageText = Strings.BackupStagePreparing;
        ProgressText = null;
        Progress = null;
        var request = new TransferRequest(IncludeMedia, IncludeOtherFiles, IncludeApps, IncludeContacts && CanTransferContacts, IncludeMessages);
        try
        {
            var result = await _transfer.TransferAsync(plan, request, new Progress<TransferProgress>(ShowProgress), work.Token).ConfigureAwait(true);
            ResultTitle = Strings.TransferDone;
            foreach (var line in Describe(request, result))
            {
                ResultLines.Add(line);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            ResultTitle = Strings.TransferCancelled;
            ResultLines.Add(Strings.TransferCancelledHint);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.TransferFailed, ex, CommandsText);
        }
        finally
        {
            IsRunning = false;
            _work = null;
            work.Dispose();
            StageText = null;
            ProgressText = null;

            // What's missing has changed: compare again before the next run.
            Plan = null;
        }
    }

    private void ShowProgress(TransferProgress p)
    {
        StageText = p.Stage switch
        {
            TransferStage.Files => Strings.TransferStageFiles,
            TransferStage.Apps => Strings.TransferStageApps,
            TransferStage.Messages => Strings.TransferStageMessages,
            TransferStage.Contacts => Strings.TransferStageContacts,
            _ => Strings.BackupStagePreparing,
        };
        Progress = p.Total > 0 ? Math.Clamp(100.0 * p.Done / p.Total, 0, 100) : null;
        ProgressText = p.Total <= 0 ? p.Current
            : p.Stage == TransferStage.Files
                ? string.Format(CultureInfo.CurrentCulture, Formats.BackupProgressBytes, Formats.Bytes(p.Done), Formats.Bytes(p.Total), p.Current ?? "")
                : string.Format(CultureInfo.CurrentCulture, Formats.BackupProgressCount, p.Done, p.Total, p.Current ?? "");
    }

    private static IEnumerable<string> Describe(TransferRequest request, TransferResult result)
    {
        if (request.Media || request.OtherFiles)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.TransferResultFiles, result.FilesCopied, Formats.Bytes(result.BytesCopied));
            if (result.FilesFailed > 0)
            {
                yield return string.Format(CultureInfo.CurrentCulture, Formats.BackupResultFilesFailed, result.FilesFailed);
            }
        }

        if (request.Apps)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.TransferResultApps, result.AppsInstalled);
            if (result.AppsFailed.Count > 0)
            {
                yield return string.Format(CultureInfo.CurrentCulture, Formats.RestoreResultAppsFailed, string.Join(", ", result.AppsFailed));
            }

            if (result.AppsInstalled > 0)
            {
                yield return Strings.RestoreAppsNoData;
            }
        }

        if (result.MessagesPath is { } path)
        {
            yield return string.Format(CultureInfo.CurrentCulture, Formats.TransferResultMessages, result.Sms ?? 0, result.Calls ?? 0,
                path.Replace("/sdcard/", "", StringComparison.Ordinal));
        }

        if (result.Contacts is 0)
        {
            yield return Strings.TransferResultNoContacts;
        }
        else if (result.ContactsImport is { } opened)
        {
            yield return opened
                ? string.Format(CultureInfo.CurrentCulture, Formats.TransferResultContacts, result.Contacts ?? 0)
                : Strings.RestoreResultContactsNoApp;
        }

        foreach (var (part, reason) in result.Skipped)
        {
            yield return BackupPageViewModel.SkipText(part, reason);
        }
    }

    /// <summary>"Show details": the commands sent to both phones.</summary>
    public string CommandsText => string.Join(Environment.NewLine + Environment.NewLine,
        new[] { Source, Target }.OfType<DeviceItemViewModel>().Distinct()
            .Select(d => d.Title + ":" + Environment.NewLine + CommandLogText.Format(_log.GetEntries(d.Serial), 20)));

    public void Dispose()
    {
        _work?.Cancel();
        Devices.Items.CollectionChanged -= OnItemsChanged;
        foreach (var item in _watched)
        {
            item.PropertyChanged -= OnDeviceChanged;
        }

        _watched.Clear();
    }
}
