using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Diagnostics;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Problems the device recorded (Android's DropBox), with a plain-language reading of each, and an overview of the last
/// 30 days per app from what this PC collected (<see cref="ICrashHistoryService"/>).
/// </summary>
public sealed partial class CrashReportsViewModel(IDiagnosticsService diagnostics, ICrashHistoryService history, TimeProvider time) : ViewModelBase, IDisposable
{
    private IReadOnlyList<CrashReport> _all = [];
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _analyze;

    public string? Serial { get; private set; }

    public ObservableCollection<CrashReportItemViewModel> Reports { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowEmpty))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Boot and kernel logs are background information, hidden unless asked for.</summary>
    [ObservableProperty]
    public partial bool ShowSystemLogs { get; set; }

    public bool ShowEmpty => IsLoaded && !IsLoading && !HasError && Reports.Count == 0;

    public string CountText => string.Format(CultureInfo.CurrentCulture, Formats.CrashCount, Reports.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial CrashReportItemViewModel? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    internal void SetDevice(string? serial)
    {
        if (serial == Serial)
        {
            return;
        }

        _load?.Cancel();
        _analyze?.Cancel();
        Serial = serial;
        _all = [];
        Reports.Clear();
        Selected = null;
        Error = null;
        IsLoaded = false;
        SetOverview(null);
        OverviewError = null;
        LoadCommand.NotifyCanExecuteChanged();
    }

    private bool CanLoad() => Serial is not null;

    [RelayCommand(CanExecute = nameof(CanLoad))]
    private async Task LoadAsync()
    {
        if (Serial is not { } serial)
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
            _all = await diagnostics.GetCrashReportsAsync(serial, token).ConfigureAwait(true);
            IsLoaded = true;
            Rebuild();
            _ = AnalyzeAsync(serial);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.CrashLoadFailed, ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void Dispose()
    {
        _load?.Dispose();
        _analyze?.Dispose();
    }

    // ---- At a glance: the last 30 days per app ----

    public ObservableCollection<CrashGroupItemViewModel> Groups { get; } = [];

    public bool HasGroups => Groups.Count > 0;

    [ObservableProperty]
    public partial bool IsAnalyzing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverview), nameof(OverviewHeadline))]
    public partial CrashOverview? Overview { get; private set; }

    public bool HasOverview => Overview is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverviewError))]
    public partial UserError? OverviewError { get; private set; }

    public bool HasOverviewError => OverviewError is not null;

    /// <summary>"3 problems in 2 apps since 05.12.2026", or "No problems since …".</summary>
    public string OverviewHeadline
    {
        get
        {
            if (Overview is not { } overview)
            {
                return "";
            }

            var since = (overview.Since ?? time.GetLocalNow().DateTime).ToString("d", CultureInfo.CurrentCulture);
            if (overview.Problems == 0)
            {
                return string.Format(CultureInfo.CurrentCulture, Formats.CrashOverviewNone, since);
            }

            var text = overview.Problems == 1
                ? Strings.CrashOverviewProblemOne
                : string.Format(CultureInfo.CurrentCulture, Formats.CrashOverviewProblems, overview.Problems);
            if (overview.Apps > 0)
            {
                text += " " + (overview.Apps == 1 ? Strings.CrashOverviewAppOne : string.Format(CultureInfo.CurrentCulture, Formats.CrashOverviewApps, overview.Apps));
            }

            return text + " " + string.Format(CultureInfo.CurrentCulture, Formats.CrashOverviewSince, since);
        }
    }

    /// <summary>Collects new reports into the history (reads those not seen yet), then groups them.</summary>
    private async Task AnalyzeAsync(string serial)
    {
        _analyze?.Cancel();
        _analyze?.Dispose();
        _analyze = new CancellationTokenSource();
        var token = _analyze.Token;
        IsAnalyzing = true;
        OverviewError = null;
        try
        {
            var collected = await history.UpdateAsync(serial, token).ConfigureAwait(true);
            if (serial == Serial)
            {
                SetOverview(CrashAnalysis.Analyze(collected, time.GetLocalNow().DateTime));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page; the list below still works.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            OverviewError = UserError.From(Strings.CrashHistoryFailed, ex);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsAnalyzing = false;
            }
        }
    }

    /// <summary>Deletes what this PC collected. Reports still on the phone (the last few days) come back right away.</summary>
    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (Serial is not { } serial)
        {
            return;
        }

        _analyze?.Cancel();
        try
        {
            await history.ClearAsync(serial, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            OverviewError = UserError.From(Strings.CrashHistoryFailed, ex);
            return;
        }

        await AnalyzeAsync(serial).ConfigureAwait(true);
    }

    private void SetOverview(CrashOverview? overview)
    {
        Overview = overview;
        Groups.Clear();
        foreach (var group in overview?.Groups ?? [])
        {
            Groups.Add(new CrashGroupItemViewModel(group));
        }

        OnPropertyChanged(nameof(HasGroups));
    }

    partial void OnShowSystemLogsChanged(bool value) => Rebuild();

    partial void OnSelectedChanged(CrashReportItemViewModel? value)
    {
        if (value is not null && Serial is { } serial)
        {
            _ = value.LoadAsync(diagnostics, serial);
        }
    }

    private void Rebuild()
    {
        Reports.Clear();
        foreach (var report in _all.Where(r => ShowSystemLogs || r.Kind != CrashKind.SystemLog))
        {
            Reports.Add(new CrashReportItemViewModel(report));
        }

        Selected = null;
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(CountText));
    }
}

public sealed partial class CrashReportItemViewModel(CrashReport report) : ViewModelBase
{
    public CrashReport Report { get; } = report;

    public string Title => Report.Process ?? Report.Tag switch
    {
        "SYSTEM_BOOT" => Strings.CrashTagBoot,
        "SYSTEM_AUDIT" => Strings.CrashTagAudit,
        "SYSTEM_FSCK" => Strings.CrashTagFsck,
        "SYSTEM_RECOVERY_LOG" => Strings.CrashTagRecovery,
        var tag when tag.StartsWith("SYSTEM_LAST_KMSG", StringComparison.Ordinal) => Strings.CrashTagLastKmsg,
        _ => KindText,
    };

    /// <summary>For screen readers: "com.example.app, App stopped, 23.11.2026 11:05".</summary>
    public string AccessibleName => $"{Title}, {KindText}, {TimeText}";

    public string KindText => KindTextOf(Report.Kind);

    internal static string KindTextOf(CrashKind kind) => kind switch
    {
        CrashKind.AppCrash => Strings.CrashKindAppCrash,
        CrashKind.AppNotResponding => Strings.CrashKindAnr,
        CrashKind.NativeCrash => Strings.CrashKindNative,
        CrashKind.SystemCrash => Strings.CrashKindSystem,
        _ => Strings.CrashKindSystemLog,
    };

    public string TimeText => Report.Time.ToString("g", CultureInfo.CurrentCulture);

    public string Subtitle => $"{KindText} · {TimeText}";

    public bool IsProblem => Report.Kind != CrashKind.SystemLog;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Explanation), nameof(ExceptionText), nameof(HasException), nameof(VersionText), nameof(HasVersion))]
    public partial CrashSummary? Summary { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContent))]
    public partial string? Content { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool HasContent => Content is not null;

    /// <summary>What it means, in plain words.</summary>
    public string Explanation => Summary?.Hint switch
    {
        CrashHint.OutOfMemory => Strings.CrashHintOutOfMemory,
        CrashHint.NullReference => Strings.CrashHintNullReference,
        CrashHint.MainThreadBlocked => Strings.CrashHintMainThreadBlocked,
        CrashHint.NativeMemoryError => Strings.CrashHintNativeMemory,
        CrashHint.Abort => Strings.CrashHintAbort,
        CrashHint.Permission => Strings.CrashHintPermission,
        CrashHint.SystemRestart => Strings.CrashHintSystemRestart,
        _ => Report.Kind == CrashKind.SystemLog ? Strings.CrashHintSystemLog : Strings.CrashHintGeneric,
    };

    public string? ExceptionText => Summary switch
    {
        { Exception: { } e, Message: { } m } => $"{e}: {m}",
        { Exception: { } e } => e,
        { Signal: { } s } => s,
        _ => null,
    };

    public bool HasException => ExceptionText is not null;

    public string? VersionText => Summary?.AppVersion;

    public bool HasVersion => VersionText is not null;

    internal async Task LoadAsync(IDiagnosticsService diagnostics, string serial)
    {
        if (Content is not null || IsLoading)
        {
            return;
        }

        IsLoading = true;
        Error = null;
        try
        {
            var content = await diagnostics.GetCrashReportAsync(serial, Report, CancellationToken.None).ConfigureAwait(true);
            if (content is null)
            {
                Error = UserError.Plain(Strings.CrashGone);
                return;
            }

            Summary = DropBox.Summarize(Report.Kind, content);
            Content = content;
        }
#pragma warning disable CA1031 // Shown in the detail pane.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.CrashOpenFailed, ex);
        }
        finally
        {
            IsLoading = false;
        }
    }
}

/// <summary>One line of the overview: an app (or Android itself) with how often and what to do.</summary>
public sealed class CrashGroupItemViewModel(CrashGroup group)
{
    public CrashGroup Group { get; } = group;

    public string Title => Group.Process switch
    {
        null => Strings.CrashGroupAndroid,
        "" => Strings.CrashGroupUnknown,
        var process => KnownApps.NameOf(process) ?? process,
    };

    public string CountText => string.Format(CultureInfo.CurrentCulture, Formats.CrashGroupCount, Group.Count);

    /// <summary>"App stopped · on 3 days · last 06.12.2026 14:02".</summary>
    public string Subtitle => string.Join(" · ",
        CrashReportItemViewModel.KindTextOf(Group.Kind),
        Group.Days == 1 ? Strings.CrashGroupDayOne : string.Format(CultureInfo.CurrentCulture, Formats.CrashGroupDays, Group.Days),
        string.Format(CultureInfo.CurrentCulture, Formats.CrashGroupLast, Group.Last.ToString("g", CultureInfo.CurrentCulture)));

    public string? SameCauseText => Group.IsRepeated
        ? string.Format(CultureInfo.CurrentCulture, Formats.CrashGroupSameCause, Group.SameCauseCount, Group.Cause)
        : null;

    public bool HasSameCause => SameCauseText is not null;

    public string? AdviceText => Group.Advice switch
    {
        CrashAdvice.UpdateApp => Strings.CrashAdviceUpdateApp,
        CrashAdvice.FreeMemory => Strings.CrashAdviceFreeMemory,
        CrashAdvice.Hangs => Strings.CrashAdviceHangs,
        CrashAdvice.Permission => Strings.CrashAdvicePermission,
        CrashAdvice.SystemUnstable => Strings.CrashAdviceSystemUnstable,
        _ => null,
    };

    public bool HasAdvice => AdviceText is not null;

    public string AccessibleName => string.Format(CultureInfo.CurrentCulture, Formats.CrashGroupAccessible, Title, Group.Count, Subtitle);
}
