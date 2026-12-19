using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// The "Battery" tab of the diagnostics page: condition with a plain verdict, live values while the tab is on screen,
/// and what used the battery since the last full charge. Can be saved as an HTML report (e.g. when selling a phone).
/// </summary>
public sealed partial class BatteryReportViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(2);
    private const int TopConsumers = 12;

    private readonly IBatteryReportService _service;
    private readonly ICompanionService _companion;
    private readonly ICommandLog _log;
    private CancellationTokenSource? _load;
    private CancellationTokenSource? _live;
    private bool _active;
    private string? _loadedSerial;

    public BatteryReportViewModel(IBatteryReportService service, ICompanionService companion, ICommandLog log)
    {
        _service = service;
        _companion = companion;
        _log = log;
    }

    public string? Serial { get; private set; }

    /// <summary>For the saved report's title.</summary>
    public string? DeviceTitle { get; private set; }

    internal string? DeviceModel { get; private set; }

    internal string? AndroidVersion { get; private set; }

    public void SetDevice(DeviceItemViewModel? device)
    {
        var serial = device?.Serial;
        DeviceTitle = device?.Title;
        DeviceModel = device?.Snapshot.Model;
        AndroidVersion = device?.Snapshot.AndroidVersion;
        if (serial == Serial)
        {
            return;
        }

        Serial = serial;
        _load?.Cancel();
        _loadedSerial = null;
        Report = null;
        Live = null;
        Error = null;
        Consumers.Clear();
        Restart();
    }

    /// <summary>Loads and refreshes only while the tab is on screen.</summary>
    public void SetActive(bool active)
    {
        if (_active == active)
        {
            return;
        }

        _active = active;
        Restart();
    }

    private void Restart()
    {
        _live?.Cancel();
        _live = null;
        if (!_active || Serial is null)
        {
            return;
        }

        if (_loadedSerial != Serial && !IsLoading)
        {
            _ = LoadAsync();
        }

        var live = new CancellationTokenSource();
        _live = live;
        _ = LiveLoopAsync(Serial, live.Token);
    }

    // ---- State ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReport))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowReport))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReport), nameof(VerdictText), nameof(VerdictExplanation), nameof(IsGood), nameof(IsWorn), nameof(IsReplace),
        nameof(HealthText), nameof(HasHealth), nameof(CapacityText), nameof(HasCapacity), nameof(CyclesText), nameof(HasCycles),
        nameof(FirstUseText), nameof(HasFirstUse), nameof(ConditionText), nameof(HasUsage), nameof(OnBatteryText), nameof(ScreenOnText),
        nameof(DischargeText), nameof(HasConsumers), nameof(TechnologyText))]
    public partial BatteryReport? Report { get; private set; }

    public bool ShowReport => Report is not null && !HasError;

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (Serial is not { } serial)
        {
            return;
        }

        _load?.Cancel();
        var load = new CancellationTokenSource();
        _load = load;
        IsLoading = true;
        Error = null;
        try
        {
            var report = await _service.GetReportAsync(serial, load.Token).ConfigureAwait(true);
            var labels = await LabelsAsync(serial, load.Token).ConfigureAwait(true);
            Report = report;
            Live = report.Live;
            _loadedSerial = serial;
            BuildConsumers(report, labels);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.BatteryReportFailed, ex, CommandLogText.Format(_log.GetEntries(serial), 10));
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                IsLoading = false;
                _load = null;
            }

            load.Dispose();
        }
    }

    private async Task<IReadOnlyDictionary<string, string>> LabelsAsync(string serial, CancellationToken token)
    {
        if (!_companion.IsAvailable)
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return (await _companion.GetAppsAsync(serial, null, token).ConfigureAwait(true))
                .GroupBy(a => a.PackageName, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dictionary<string, string>(); // package names instead
        }
    }

    private async Task LiveLoopAsync(string serial, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(LiveInterval, token).ConfigureAwait(true);
                try
                {
                    var live = await _service.GetLiveAsync(serial, token).ConfigureAwait(true);
                    if (serial == Serial)
                    {
                        Live = live;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A device that disconnects stops answering; the next round (or a new device) tries again.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- Condition ----

    private BatteryInfo? Battery => Report?.Battery;

    public string VerdictText => Report?.Verdict switch
    {
        BatteryVerdict.Good => Strings.BatteryVerdictGood,
        BatteryVerdict.Worn => Strings.BatteryVerdictWorn,
        BatteryVerdict.Replace => Strings.BatteryVerdictReplace,
        _ => Strings.BatteryVerdictUnknown,
    };

    public string VerdictExplanation => Report?.Verdict switch
    {
        BatteryVerdict.Good => Strings.BatteryVerdictGoodText,
        BatteryVerdict.Worn => Strings.BatteryVerdictWornText,
        BatteryVerdict.Replace => Strings.BatteryVerdictReplaceText,
        _ => Strings.BatteryVerdictUnknownText,
    };

    public bool IsGood => Report?.Verdict == BatteryVerdict.Good;

    public bool IsWorn => Report?.Verdict == BatteryVerdict.Worn;

    public bool IsReplace => Report?.Verdict == BatteryVerdict.Replace;

    public bool HasHealth => Battery?.HealthPercent is not null;

    public string HealthText => Battery?.HealthPercent is { } p ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportHealth, p) : "–";

    public bool HasCapacity => Report?.FullMah is not null;

    public string CapacityText => Report switch
    {
        { FullMah: { } full, DesignMah: { } design } => string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportCapacityOfDesign, full, design),
        { FullMah: { } full } => string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportCapacity, full),
        _ => "–",
    };

    public bool HasCycles => Battery?.CycleCount is not null;

    public string CyclesText => Battery?.CycleCount?.ToString("N0", CultureInfo.CurrentCulture) ?? "–";

    public bool HasFirstUse => Battery?.FirstUseDate is not null;

    public string FirstUseText => Battery?.FirstUseDate is { } d
        ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportFirstUse, d.ToString("d", CultureInfo.CurrentCulture), Age(d))
        : "–";

    public string ConditionText => Battery?.Health switch
    {
        BatteryHealth.Good => Strings.BatteryHealthGood,
        BatteryHealth.Overheat => Strings.BatteryHealthOverheat,
        BatteryHealth.Dead => Strings.BatteryHealthDead,
        BatteryHealth.OverVoltage => Strings.BatteryHealthOverVoltage,
        BatteryHealth.Failure => Strings.BatteryHealthFailure,
        BatteryHealth.Cold => Strings.BatteryHealthCold,
        _ => Strings.BatteryHealthUnknown,
    };

    public string TechnologyText => Battery?.Technology ?? "–";

    private static string Age(DateOnly since)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var months = ((today.Year - since.Year) * 12) + today.Month - since.Month - (today.Day < since.Day ? 1 : 0);
        return months >= 12
            ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportAgeYears, months / 12, months % 12)
            : string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportAgeMonths, Math.Max(0, months));
    }

    // ---- Now ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLive), nameof(LevelText), nameof(LevelPercent), nameof(StatusText), nameof(CurrentText), nameof(HasCurrent),
        nameof(PowerText), nameof(HasPower), nameof(VoltageText), nameof(TemperatureText), nameof(IsHot), nameof(ChargerText), nameof(HasCharger))]
    public partial BatteryLive? Live { get; private set; }

    public bool HasLive => Live is not null;

    public double LevelPercent => Live?.Battery.LevelPercent ?? 0;

    public string LevelText => Live?.Battery.LevelPercent is { } level ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportLevel, level) : "–";

    private bool IsCharging => Live?.Battery.Status is BatteryStatus.Charging;

    public string StatusText => Live?.Battery.Status switch
    {
        BatteryStatus.Charging => Strings.BatteryCharging,
        BatteryStatus.Full => Strings.BatteryFull,
        BatteryStatus.NotCharging => Strings.BatteryNotCharging,
        _ => Strings.BatteryDischarging,
    };

    public bool HasCurrent => Live?.CurrentMilliamps is not null;

    public string CurrentText => Live?.CurrentMilliamps is { } ma
        ? string.Format(CultureInfo.CurrentCulture, IsCharging ? Formats.BatteryReportCharging : Formats.BatteryReportDraining, ma)
        : "–";

    public bool HasPower => Live?.Watts is not null;

    public string PowerText => Live?.Watts is { } w ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportWatts, w) : "–";

    public string VoltageText => Live?.Battery.VoltageMillivolts is { } mv ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportVolts, mv / 1000.0) : "–";

    public string TemperatureText => Live?.Battery.TemperatureCelsius is { } c ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportCelsius, c) : "–";

    /// <summary>Above 40 °C batteries age faster; above 45 °C Android starts slowing the charge.</summary>
    public bool IsHot => Live?.Battery.TemperatureCelsius is > 40;

    public bool HasCharger => Live?.Battery.PowerSource is not null;

    public string ChargerText => Live?.Battery.PowerSource is { } source
        ? Live.ChargerWatts is { } w ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportCharger, Source(source), w) : Source(source)
        : Strings.BatteryReportNoCharger;

    private static string Source(string source) => source switch
    {
        "AC" => Strings.BatteryReportSourceAc,
        "Wireless" => Strings.BatteryReportSourceWireless,
        "Dock" => Strings.BatteryReportSourceDock,
        _ => Strings.BatteryReportSourceUsb,
    };

    // ---- Since the last full charge ----

    private BatteryUsage? Usage => Report?.Usage;

    public bool HasUsage => Usage is not null;

    public string OnBatteryText => Usage?.OnBattery is { } t ? Span(t) : "–";

    public string ScreenOnText => Usage?.ScreenOn is { } t ? Span(t) : "–";

    public string DischargeText => Usage?.DischargeMah is { } mah ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportMah, mah) : "–";

    public ObservableCollection<BatteryConsumerViewModel> Consumers { get; } = [];

    public bool HasConsumers => Consumers.Count > 0;

    private static string Span(TimeSpan t) => t.TotalDays >= 1
        ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportDaysHours, (int)t.TotalDays, t.Hours)
        : t.TotalHours >= 1
            ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportHoursMinutes, (int)t.TotalHours, t.Minutes)
            : string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportMinutes, Math.Max(1, (int)Math.Round(t.TotalMinutes)));

    private void BuildConsumers(BatteryReport report, IReadOnlyDictionary<string, string> labels)
    {
        Consumers.Clear();
        if (report.Usage is not { } usage)
        {
            OnPropertyChanged(nameof(HasConsumers));
            return;
        }

        var all = usage.Apps.Concat(usage.Components).OrderByDescending(c => c.Milliamphours).Take(TopConsumers).ToList();
        var total = usage.Apps.Concat(usage.Components).Sum(c => c.Milliamphours);
        var largest = all.Count > 0 ? all[0].Milliamphours : 1;
        foreach (var consumer in all)
        {
            Consumers.Add(new BatteryConsumerViewModel(Name(consumer, report, labels), consumer.IsApp && consumer.Uid >= BatteryReportParsers.FirstAppUid,
                consumer.Milliamphours, total > 0 ? 100 * consumer.Milliamphours / total : 0, 100 * consumer.Milliamphours / largest));
        }

        OnPropertyChanged(nameof(HasConsumers));
    }

    private static string Name(BatteryConsumer consumer, BatteryReport report, IReadOnlyDictionary<string, string> labels)
    {
        if (!consumer.IsApp)
        {
            return consumer.Key switch
            {
                "screen" => Strings.BatteryPartScreen,
                "cpu" => Strings.BatteryPartCpu,
                "wifi" => Strings.BatteryPartWifi,
                "mobile_radio" => Strings.BatteryPartMobile,
                "bluetooth" => Strings.BatteryPartBluetooth,
                "gnss" => Strings.BatteryPartGps,
                "camera" => Strings.BatteryPartCamera,
                "audio" => Strings.BatteryPartAudio,
                "video" => Strings.BatteryPartVideo,
                "sensors" => Strings.BatteryPartSensors,
                "wakelock" => Strings.BatteryPartWakelock,
                "ambient_display" => Strings.BatteryPartAmbientDisplay,
                "GPU" => Strings.BatteryPartGpu,
                "flashlight" => Strings.BatteryPartFlashlight,
                "idle" => Strings.BatteryPartIdle,
                "phone" => Strings.BatteryPartPhone,
                _ => consumer.Key,
            };
        }

        return consumer.Uid switch
        {
            BatteryReportParsers.RootUid => Strings.BatteryUidKernel,
            BatteryReportParsers.SystemUid => Strings.BatteryUidSystem,
            < BatteryReportParsers.FirstAppUid => Strings.BatteryUidService,
            { } uid when report.PackagesByUid.TryGetValue(uid, out var packages) && packages.Count > 0
                => labels.GetValueOrDefault(packages[0]) ?? packages[0],
            _ => Strings.BatteryUidUnknownApp,
        };
    }

    // ---- Saved report ----

    /// <summary>"Battery report Pixel 7 2026-12-03" (the view adds .html).</summary>
    public string SuggestedFileName
    {
        get
        {
            var invalid = Path.GetInvalidFileNameChars();
            var device = new string([.. (DeviceTitle ?? "Android").Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
            return $"{Strings.BatteryReportFileName} {device} {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedMessage))]
    public partial string? SavedMessage { get; private set; }

    public bool HasSavedMessage => SavedMessage is not null;

    private string? _savedPath;

    internal async Task SaveAsync(string path)
    {
        if (Report is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, Html(), new UTF8Encoding(false)).ConfigureAwait(true);
            _savedPath = path;
            SavedMessage = string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportSaved, Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.BatteryReportSaveFailed, ex);
        }
    }

    [RelayCommand]
    private void OpenSaved()
    {
        if (_savedPath is { } path && File.Exists(path))
        {
            UrlLauncher.Open(path);
        }
    }

    [RelayCommand]
    private void DismissSaved() => SavedMessage = null;

    /// <summary>A self-contained page (no scripts, no external files) that prints well. No serial number or IMEI.</summary>
    private string Html()
    {
        static string E(string? text) => WebUtility.HtmlEncode(text ?? "–");
        var html = new StringBuilder();
        var lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        html.Append(CultureInfo.InvariantCulture, $"<!doctype html><html lang=\"{lang}\"><head><meta charset=\"utf-8\"><title>{E(Strings.BatteryReportTitle)} – {E(DeviceTitle)}</title>")
            .Append("<style>body{font-family:'Segoe UI',system-ui,sans-serif;max-width:760px;margin:40px auto;padding:0 20px;color:#1d1d1f}")
            .Append("h1{font-size:28px;margin:0}h2{font-size:18px;margin:32px 0 8px}.sub{color:#6e6e73;margin:4px 0 24px}")
            .Append(".verdict{border-radius:12px;padding:16px 20px;background:#f5f5f7}.verdict b{font-size:20px}")
            .Append(".good{background:#e8f6ec}.worn{background:#fff4e0}.replace{background:#fdeaea}")
            .Append("table{border-collapse:collapse;width:100%}td{padding:6px 0;border-bottom:1px solid #e5e5ea;vertical-align:top}td:first-child{color:#6e6e73;width:45%}")
            .Append(".bar{background:#e5e5ea;border-radius:3px;height:6px}.bar div{background:#0a84ff;border-radius:3px;height:6px}")
            .Append(".note{color:#6e6e73;font-size:13px;margin-top:24px}</style></head><body>");
        html.Append(CultureInfo.InvariantCulture, $"<h1>{E(Strings.BatteryReportTitle)}</h1>");
        var sub = string.Join(" · ", new[] { DeviceTitle, DeviceModel, AndroidVersion is null ? null : "Android " + AndroidVersion, DateTime.Now.ToString("g", CultureInfo.CurrentCulture) }.Where(s => !string.IsNullOrEmpty(s)));
        html.Append(CultureInfo.InvariantCulture, $"<p class=\"sub\">{E(sub)}</p>");
        var css = Report?.Verdict switch { BatteryVerdict.Good => "good", BatteryVerdict.Worn => "worn", BatteryVerdict.Replace => "replace", _ => "" };
        html.Append(CultureInfo.InvariantCulture, $"<div class=\"verdict {css}\"><b>{E(VerdictText)}</b><br>{E(VerdictExplanation)}</div>");

        html.Append(CultureInfo.InvariantCulture, $"<h2>{E(Strings.BatteryReportCondition)}</h2><table>");
        void Row(string label, string value, bool show = true)
        {
            if (show)
            {
                html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(label)}</td><td>{E(value)}</td></tr>");
            }
        }

        Row(Strings.BatteryFieldHealthPercent, HealthText, HasHealth);
        Row(Strings.BatteryReportCapacityLabel, CapacityText, HasCapacity);
        Row(Strings.BatteryFieldCycles, CyclesText, HasCycles);
        Row(Strings.BatteryFieldFirstUse, FirstUseText, HasFirstUse);
        Row(Strings.BatteryFieldCondition, ConditionText);
        Row(Strings.BatteryFieldTechnology, TechnologyText);
        Row(Strings.BatteryFieldLevel, LevelText);
        Row(Strings.BatteryFieldTemperature, TemperatureText);
        html.Append("</table>");

        if (HasUsage)
        {
            html.Append(CultureInfo.InvariantCulture, $"<h2>{E(Strings.BatteryReportSinceCharge)}</h2><table>");
            Row(Strings.BatteryReportOnBattery, OnBatteryText);
            Row(Strings.BatteryReportScreenOn, ScreenOnText);
            Row(Strings.BatteryReportDischarge, DischargeText);
            foreach (var c in Consumers)
            {
                html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(c.Name)}</td><td>{E(c.ShareText)}<div class=\"bar\"><div style=\"width:{c.Bar.ToString("0", CultureInfo.InvariantCulture)}%\"></div></div></td></tr>");
            }

            html.Append("</table>");
        }

        html.Append(CultureInfo.InvariantCulture, $"<p class=\"note\">{E(Strings.BatteryReportEstimateNote)}</p>");
        html.Append(CultureInfo.InvariantCulture, $"<p class=\"note\">{E(Strings.BatteryReportCreatedWith)}</p></body></html>");
        return html.ToString();
    }

    public void Dispose()
    {
        _load?.Cancel();
        _live?.Cancel();
    }
}

/// <summary>One line of "what used the battery".</summary>
public sealed class BatteryConsumerViewModel(string name, bool isApp, double milliamphours, double sharePercent, double bar)
{
    public string Name { get; } = name;

    public bool IsApp { get; } = isApp;

    /// <summary>0–100, relative to the largest consumer (for the bar).</summary>
    public double Bar { get; } = bar;

    public string ShareText { get; } = string.Format(CultureInfo.CurrentCulture, Formats.BatteryReportShare, sharePercent, milliamphours);
}
