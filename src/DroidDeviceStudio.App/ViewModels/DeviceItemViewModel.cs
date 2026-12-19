using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.Settings;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>One device row and the device page. All texts come from <see cref="Strings"/>.</summary>
public sealed partial class DeviceItemViewModel : ViewModelBase, IDisposable
{
    private const string Dash = "–";

    private readonly IDeviceInfoService _info;
    private readonly IDevicePowerService _power;
    private readonly IScreenshotService _screenshots;
    private readonly IMirrorService _mirror;
    private readonly AppSettings _settings;
    private readonly ICommandLog _log;
    private readonly Action _refresh;
    private readonly CancellationTokenSource _lifetime = new();

    internal DeviceItemViewModel(DeviceSnapshot snapshot, IDeviceInfoService info, IDevicePowerService power, IScreenshotService screenshots, IMirrorService mirror, AppSettings settings, ICommandLog log, Action refresh, bool expertMode, bool companionAvailable)
    {
        _expertMode = expertMode;
        _companionAvailable = companionAvailable;
        _info = info;
        _power = power;
        _screenshots = screenshots;
        _mirror = mirror;
        _settings = settings;
        _log = log;
        _refresh = refresh;
        Snapshot = snapshot;
    }

    [ObservableProperty]
    public partial DeviceSnapshot Snapshot { get; set; }

    public string Serial => Snapshot.Serial;

    // ---- Names and state ----

    public string Title => Details?.Identity.MarketingName ?? Snapshot.DisplayName ?? UsbName ?? Strings.DeviceUnknownName;

    /// <summary>
    /// Before adb may talk to the phone (unauthorized): the name Windows knows from USB, e.g. "Google Pixel 7" or
    /// "Samsung device". Never the user's own device name (that one often contains their name).
    /// </summary>
    public string? UsbName
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>Sidebar line under the name: "Android 16", or the state while not ready.</summary>
    public string Subtitle => IsOk && Snapshot.AndroidVersion is { } version
        ? string.Format(CultureInfo.CurrentCulture, IsWireless ? Formats.AndroidVersionWireless : Formats.AndroidVersionShort, version)
        : StateText;

    /// <summary>Connected over WLAN (wireless debugging or <c>adb tcpip</c>), not over the cable.</summary>
    public bool IsWireless => Snapshot.Connection == DeviceConnection.Network;

    /// <summary>"Connect over Wi-Fi": a ready phone on the cable can be switched to WLAN.</summary>
    public bool CanSwitchToWifi => IsOk && !IsWireless;

    /// <summary>Under the page title: "SM-F721B · 128 GB".</summary>
    public string HeaderSubtitle
    {
        get
        {
            var parts = new List<string>();
            if (Snapshot.Model is { } model && model != Title)
            {
                parts.Add(model);
            }

            if (Details?.Storage?.NominalGigabytes is { } gb)
            {
                parts.Add(Gigabytes(gb));
            }

            if (IsWireless)
            {
                parts.Add(Strings.DeviceConnectedWireless);
            }

            return string.Join(" · ", parts);
        }
    }

    public string StateText => Snapshot.State switch
    {
        DeviceState.Connecting => Strings.StateConnecting,
        DeviceState.Ready => Strings.StateReady,
        DeviceState.Unauthorized => Strings.StateUnauthorized,
        DeviceState.Authorizing => Strings.StateAuthorizing,
        DeviceState.Offline => Strings.StateOffline,
        DeviceState.Recovery => Strings.StateRecovery,
        DeviceState.Sideload => Strings.StateSideload,
        DeviceState.Fastboot => Strings.StateFastboot,
        DeviceState.Restarting => Strings.StateRestarting,
        DeviceState.Locked => Strings.StateLocked,
        _ => Strings.StateError,
    };

    public string? Hint => Snapshot.State switch
    {
        DeviceState.Ready => null,
        DeviceState.Connecting => Strings.HintConnecting,
        DeviceState.Unauthorized => Strings.HintUnauthorized,
        DeviceState.Authorizing => Strings.HintAuthorizing,
        DeviceState.Offline => Strings.HintOffline,
        DeviceState.Recovery => Strings.HintRecovery,
        DeviceState.Sideload => Strings.HintSideload,
        DeviceState.Fastboot => Strings.HintFastboot,
        DeviceState.Restarting => Strings.HintRestarting,
        DeviceState.Locked => Strings.HintLocked,
        _ => Strings.HintError,
    };

    public bool HasHint => Hint is not null;

    public bool IsUnauthorized => Snapshot.State == DeviceState.Unauthorized;

    /// <summary>Name for screen readers, e.g. "Galaxy Z Flip4, Connected".</summary>
    public string AccessibleName => string.Format(CultureInfo.CurrentCulture, Formats.AccessibleDevice, Title, StateText);

    public bool IsOk => Snapshot.State == DeviceState.Ready;

    public bool IsAttention => Snapshot.State is DeviceState.Unauthorized or DeviceState.Authorizing or DeviceState.Offline or DeviceState.Locked
        or DeviceState.Recovery or DeviceState.Sideload or DeviceState.Fastboot;

    public bool IsError => Snapshot.State == DeviceState.Error;

    public bool CanRetry => Snapshot.State is DeviceState.Error or DeviceState.Offline;

    public string? ErrorDetails => Snapshot.Error;

    public bool HasErrorDetails => !string.IsNullOrEmpty(Snapshot.Error);

    [RelayCommand]
    private void Retry() => _refresh();

    // Every derived text depends on the snapshot: refresh all bindings at once.
    partial void OnSnapshotChanged(DeviceSnapshot value)
    {
        if (value.State != DeviceState.Ready)
        {
            // Restarting, unauthorized …: details are stale; read again once ready.
            Details = null;
            DetailsError = null;
        }

        if (value.State != DeviceState.Restarting)
        {
            IsPowerActionRunning = false;
        }

        PendingAction = null;
        UpdatePowerActions();
        OnPropertyChanged(string.Empty);
        LoadDetailsIfNeeded();
        if (value.State == DeviceState.Ready && MirrorDisplays.Count == 0)
        {
            _ = LoadMirrorDisplaysAsync();
        }
    }

    private bool _disposed;

    private bool TryGetLifetime(out CancellationToken token)
    {
        token = _disposed ? default : _lifetime.Token;
        return !_disposed;
    }

    /// <summary>The device left: running reads and actions stop.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        ScreenshotPreview?.Dispose();
    }

    // ---- Quick actions: restart into …, power off. Each asks once with a plain explanation. ----

    private bool _expertMode;

    /// <summary>This build carries the companion APK, so companion features can install it when needed.</summary>
    private readonly bool _companionAvailable;

    /// <summary>
    /// The maintenance modes (recovery, bootloader, download) are expert tools while Android runs. In those
    /// modes the way back (restart) is always offered.
    /// </summary>
    /// <summary>Expert tools on the device page (e.g. "All device details").</summary>
    public bool IsExpertMode => _expertMode;

    internal bool ExpertMode
    {
        get => _expertMode;
        set
        {
            _expertMode = value;
            UpdatePowerActions();
            // Feature states depend on the expert mode; toggling it is rare, so refreshing everything is fine.
            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>
    /// How a feature looks on this device right now. Feature properties call this as computed getters; they refresh
    /// with every snapshot change and expert mode toggle.
    /// </summary>
    internal FeatureState Feature(Capability capability) => FeatureState.For(capability, new CapabilityContext(Snapshot, _expertMode, HasCompanion: _companionAvailable));

    private void UpdatePowerActions()
    {
        var targets = _power.AvailableTargets(Snapshot)
            .Where(t => _expertMode || Snapshot.State != DeviceState.Ready || t is RebootTarget.System or RebootTarget.PowerOff);
        PowerActions = [.. targets.Select(t => new PowerActionViewModel(t))];
        OnPropertyChanged(nameof(HasPowerActions));
        OnPropertyChanged(nameof(CanPowerAction));
    }

    [ObservableProperty]
    public partial IReadOnlyList<PowerActionViewModel> PowerActions { get; private set; } = [];

    public bool HasPowerActions => PowerActions.Count > 0;

    /// <summary>"Erase device …": a ready device (without the companion the window offers the phone's own reset screen).</summary>
    public bool CanWipe => IsOk;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingAction))]
    public partial PowerActionViewModel? PendingAction { get; private set; }

    public bool HasPendingAction => PendingAction is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPowerAction))]
    public partial bool IsPowerActionRunning { get; private set; }

    public bool CanPowerAction => HasPowerActions && !IsPowerActionRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPowerMessage))]
    public partial string? PowerMessage { get; private set; }

    public bool HasPowerMessage => PowerMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPowerError))]
    public partial UserError? PowerError { get; private set; }

    public bool HasPowerError => PowerError is not null;

    [RelayCommand]
    private void RequestAction(PowerActionViewModel? action)
    {
        PowerMessage = null;
        PowerError = null;
        PendingAction = action;
    }

    [RelayCommand]
    private void CancelAction() => PendingAction = null;

    [RelayCommand]
    private async Task ConfirmActionAsync()
    {
        if (PendingAction is not { } action || IsPowerActionRunning)
        {
            return;
        }

        PendingAction = null;
        IsPowerActionRunning = true;
        PowerMessage = Strings.PowerSending;
        if (!TryGetLifetime(out var token))
        {
            return;
        }

        try
        {
            var left = await _power.RebootAsync(Snapshot, action.Target, token).ConfigureAwait(true);
            if (action.Target == RebootTarget.PowerOff)
            {
                PowerMessage = Strings.PowerOffSent;
            }
            else if (!left)
            {
                // Accepted but ignored (seen with locked bootloaders and some vendor recoveries).
                IsPowerActionRunning = false;
                PowerMessage = Strings.PowerNoEffect;
            }
            else
            {
                PowerMessage = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown to the user with the technical details.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            IsPowerActionRunning = false;
            PowerMessage = null;
            PowerError = UserError.From(Strings.PowerFailed, ex, CommandsText);
        }
    }

    // ---- Details (ready devices only) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetailsLoading))]
    public partial bool IsLoadingDetails { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetailsError))]
    public partial UserError? DetailsError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails), nameof(ShowDetailsLoading))]
    public partial DeviceDetails? Details { get; private set; }

    public bool HasDetails => Details is not null && IsOk;

    public bool ShowDetailsLoading => IsLoadingDetails && Details is null;

    public bool ShowDetailsError => DetailsError is not null && IsOk;

    /// <summary>Not ready (not authorized, fastboot …): say what becomes available instead of empty rows.</summary>
    public bool ShowDetailsNeedReady => !IsOk && Snapshot.State != DeviceState.Restarting;

    private void LoadDetailsIfNeeded()
    {
        if (IsOk && Details is null && !IsLoadingDetails && DetailsError is null)
        {
            _ = LoadDetailsAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshDetailsAsync()
    {
        if (IsOk && !IsLoadingDetails)
        {
            await LoadDetailsAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadDetailsAsync()
    {
        if (!TryGetLifetime(out var token))
        {
            return;
        }

        IsLoadingDetails = true;
        DetailsError = null;
        try
        {
            Details = await _info.GetAsync(Serial, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown on the page with a retry button.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DetailsError = UserError.From(Strings.DetailsFailed, ex, CommandsText);
        }
        finally
        {
            IsLoadingDetails = false;
            OnPropertyChanged(string.Empty); // all formatted detail texts below
        }
    }

    /// <summary>"Show details" of the page: what the app asked the device, with the raw answers.</summary>
    public string CommandsText => CommandLogText.Format(_log.GetEntries(Serial), 40);

    // ---- Formatted values ----

    private DeviceIdentity? Identity => Details?.Identity;

    /// <summary>
    /// Finds the device's data on the PC (backups). From the hardware serial number: over WLAN the adb serial is an
    /// address, so it stays null there until the details are read.
    /// </summary>
    public string? DeviceKey => Identity?.SerialNumber is { Length: > 0 } number && number != Serial ? DeviceKeys.From(number)
        : IsWireless ? null : DeviceKeys.From(Serial);

    public string ModelText => Identity?.Model ?? Snapshot.Model ?? Dash;

    /// <summary>Android reports "samsung", "Google": capitalize like a name.</summary>
    public string ManufacturerText => (Identity?.Manufacturer ?? Snapshot.Manufacturer) is { Length: > 0 } m
        ? char.ToUpper(m[0], CultureInfo.CurrentCulture) + m[1..]
        : Dash;

    public string CodeNameText => Identity?.CodeName ?? Snapshot.CodeName ?? Dash;

    public string ChipText => Identity?.Chip ?? Dash;

    public string AndroidText => (Identity?.AndroidVersion ?? Snapshot.AndroidVersion, Identity?.Sdk ?? Snapshot.Sdk) switch
    {
        (null, _) => Dash,
        (var v, null) => v,
        (var v, var sdk) => string.Format(CultureInfo.CurrentCulture, Formats.AndroidVersionLong, v, sdk),
    };

    public string SecurityPatchText => Identity?.SecurityPatch is { } patch ? LongDate(patch) : Dash;

    public string BuildText => Identity?.BuildNumber ?? Dash;

    public string BasebandText => Identity?.Baseband ?? Dash;

    public bool HasBaseband => Identity?.Baseband is not null;

    public string KernelText => Identity?.Kernel ?? Dash;

    public string SerialNumberText => Identity?.SerialNumber ?? Dash;

    public string Imei1Text => Details?.Imei.Imei1 ?? Dash;

    public string Imei2Text => Details?.Imei.Imei2 ?? Dash;

    public bool HasImei => Details?.Imei.Imei1 is not null;

    public bool HasImei2 => Details?.Imei.Imei2 is not null;

    /// <summary>Honest about the limit: why there is no IMEI.</summary>
    public string? ImeiUnavailableText => Details?.Imei.UnavailableReason switch
    {
        ImeiUnavailableReason.NoTelephony => Strings.ImeiNoTelephony,
        ImeiUnavailableReason.NotPermitted => Strings.ImeiNotPermitted,
        _ => null,
    };

    public bool HasImeiUnavailable => Details is not null && !HasImei && ImeiUnavailableText is not null;

    // Storage and memory

    public bool HasStorage => Details?.Storage is not null;

    public double StorageUsedPercent => Details?.Storage is { TotalBytes: > 0 } s ? 100.0 * s.UsedBytes / s.TotalBytes : 0;

    public string StorageUsedText => Details?.Storage is { } s
        ? string.Format(CultureInfo.CurrentCulture, Formats.StorageUsed, Size(s.UsedBytes), Size(s.TotalBytes))
        : Dash;

    public string StorageFreeText => Details?.Storage is { } s
        ? string.Format(CultureInfo.CurrentCulture, Formats.StorageFree, Size(s.FreeBytes))
        : string.Empty;

    public string CapacityText => Details?.Storage?.NominalGigabytes is { } gb ? Gigabytes(gb) : Dash;

    public string MemoryText => Details?.Memory?.NominalGigabytes is { } gb ? Gigabytes(gb) : Dash;

    // Battery

    public bool HasBattery => Details?.Battery?.LevelPercent is not null;

    private BatteryInfo? Battery => Details?.Battery;

    public string BatteryLevelText => Battery?.LevelPercent is { } level
        ? string.Format(CultureInfo.CurrentCulture, Formats.BatteryLevel, level, Battery.Status switch
        {
            BatteryStatus.Charging => Strings.BatteryCharging,
            BatteryStatus.Full => Strings.BatteryFull,
            BatteryStatus.NotCharging => Strings.BatteryNotCharging,
            _ => Strings.BatteryDischarging,
        })
        : Dash;

    public string BatteryConditionText => Battery?.Health switch
    {
        BatteryHealth.Good => Strings.BatteryHealthGood,
        BatteryHealth.Overheat => Strings.BatteryHealthOverheat,
        BatteryHealth.Dead => Strings.BatteryHealthDead,
        BatteryHealth.OverVoltage => Strings.BatteryHealthOverVoltage,
        BatteryHealth.Failure => Strings.BatteryHealthFailure,
        BatteryHealth.Cold => Strings.BatteryHealthCold,
        _ => Dash,
    };

    public bool HasBatteryHealthPercent => Battery?.HealthPercent is not null;

    public string BatteryHealthPercentText => Battery?.HealthPercent is { } p
        ? string.Format(CultureInfo.CurrentCulture, Formats.Estimate, string.Format(CultureInfo.CurrentCulture, Formats.Percent, p))
        : Dash;

    public string BatteryTemperatureText => Battery?.TemperatureCelsius is { } c
        ? string.Format(CultureInfo.CurrentCulture, Formats.Temperature, c.ToString("0.#", CultureInfo.CurrentCulture))
        : Dash;

    public string BatteryVoltageText => Battery?.VoltageMillivolts is { } mv
        ? string.Format(CultureInfo.CurrentCulture, Formats.Voltage, (mv / 1000.0).ToString("0.00", CultureInfo.CurrentCulture))
        : Dash;

    public string BatteryTechnologyText => Battery?.Technology ?? Dash;

    public bool HasBatteryCycles => Battery?.CycleCount is not null;

    public string BatteryCyclesText => Battery?.CycleCount?.ToString(CultureInfo.CurrentCulture) ?? Dash;

    public bool HasBatteryFirstUse => Battery?.FirstUseDate is not null;

    public string BatteryFirstUseText => Battery?.FirstUseDate is { } date ? LongDate(date) : Dash;

    public string PowerSourceText => Battery?.PowerSource ?? Strings.BatteryNotPlugged;

    // Samsung

    public bool HasSamsung => Details?.Samsung is not null;

    private SamsungInfo? SamsungInfo => Details?.Samsung;

    public string ColorText => SamsungInfo switch
    {
        { ColorName: { } name, ColorCode: { } code } => $"{name} ({code})",
        { ColorCode: { } code } => string.Format(CultureInfo.CurrentCulture, Formats.ColorCodeOnly, code),
        _ => Dash,
    };

    public string SalesCodeText => SamsungInfo?.SalesCode is { } csc
        ? SamsungInfo.SalesRegion is { } region ? $"{csc} · {RegionName(region)}" : csc
        : Dash;

    public string ProductCodeText => SamsungInfo?.ProductCode ?? Dash;

    public bool HasManufactured => SamsungInfo?.ManufacturedEstimate is not null;

    public string ManufacturedText => SamsungInfo?.ManufacturedEstimate is { } date
        ? string.Format(CultureInfo.CurrentCulture, Formats.Estimate, date.ToString("Y", CultureInfo.CurrentCulture))
        : Dash;

    private static string RegionName(string iso)
    {
        if (iso == "EU")
        {
            return Strings.RegionEurope;
        }

        try
        {
            return new RegionInfo(iso).DisplayName;
        }
        catch (ArgumentException)
        {
            return iso;
        }
    }

    /// <summary>The long date without the weekday: "5. August 2026", "August 5, 2026".</summary>
    private static string LongDate(DateOnly date)
    {
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.LongDatePattern;
        foreach (var weekday in new[] { "dddd, ", "dddd ", ", dddd", " dddd", "dddd" })
        {
            pattern = pattern.Replace(weekday, string.Empty, StringComparison.Ordinal);
        }

        return date.ToString(pattern.Trim(), CultureInfo.CurrentCulture);
    }

    private static string Gigabytes(int gigabytes)
        => string.Format(CultureInfo.CurrentCulture, Formats.Gigabytes, gigabytes.ToString(CultureInfo.CurrentCulture));

    /// <summary>Decimal units like the box: 64 GB, 1000 GB.</summary>
    private static string Size(long bytes)
    {
        var gb = bytes / 1_000_000_000.0;
        var value = gb >= 100 ? gb.ToString("0", CultureInfo.CurrentCulture) : gb.ToString("0.#", CultureInfo.CurrentCulture);
        return string.Format(CultureInfo.CurrentCulture, Formats.Gigabytes, value);
    }
}

/// <summary>One quick action button and its confirmation text.</summary>
public sealed class PowerActionViewModel(RebootTarget target)
{
    public RebootTarget Target { get; } = target;

    public string Label => Target switch
    {
        RebootTarget.System => Strings.ActionRestart,
        RebootTarget.Recovery => Strings.ActionRecovery,
        RebootTarget.Bootloader => Strings.ActionBootloader,
        RebootTarget.Download => Strings.ActionDownloadMode,
        _ => Strings.ActionPowerOff,
    };

    public string Confirmation => Target switch
    {
        RebootTarget.System => Strings.ConfirmRestart,
        RebootTarget.Recovery => Strings.ConfirmRecovery,
        RebootTarget.Bootloader => Strings.ConfirmBootloader,
        RebootTarget.Download => Strings.ConfirmDownloadMode,
        _ => Strings.ConfirmPowerOff,
    };
}

/// <summary>The command log as plain text for "Show details".</summary>
internal static class CommandLogText
{
    private const int MaxOutputChars = 4000;

    public static string Format(IReadOnlyList<CommandRecord> records, int last)
    {
        var text = new StringBuilder();
        foreach (var record in records.Skip(Math.Max(0, records.Count - last)))
        {
            text.Append(CultureInfo.InvariantCulture, $"[{record.StartedAt:HH:mm:ss}] {record.CommandLine}");
            text.Append(CultureInfo.InvariantCulture, $"  ({record.Duration.TotalMilliseconds:0} ms");
            if (record.ExitCode is { } exit)
            {
                text.Append(CultureInfo.InvariantCulture, $", exit {exit}");
            }

            text.AppendLine(")");
            if (record.Error is { } error)
            {
                text.Append("  ! ").AppendLine(error);
            }

            var output = record.Output.Length > MaxOutputChars ? record.Output[..MaxOutputChars] + " …" : record.Output;
            foreach (var line in output.TrimEnd().Split('\n'))
            {
                if (line.Length > 0)
                {
                    text.Append("  ").AppendLine(line.TrimEnd('\r'));
                }
            }

            if (record.ErrorOutput.Length > 0)
            {
                text.Append("  stderr: ").AppendLine(record.ErrorOutput.Trim());
            }
        }

        return text.Length == 0 ? "–" : text.ToString().TrimEnd();
    }
}
