using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Diagnostics;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>A temperature in the power tab.</summary>
public sealed record TemperatureRowViewModel(string Label, string Name, string Value, bool IsHot);

/// <summary>One line of the hardware check: present (✓) or not.</summary>
public sealed record HardwareRowViewModel(string Label, string Value, bool IsPresent)
{
    public string Mark => IsPresent ? "✓" : "–";
}

public sealed record HardwareGroupViewModel(string Title, IReadOnlyList<HardwareRowViewModel> Rows);

/// <summary>A paired Bluetooth device in the accessories card.</summary>
public sealed record PairedDeviceViewModel(string Icon, string Name, string Kind, bool Active);

/// <summary>
/// Storage (speed test, wear), power (live current, temperatures, throttling) and the hardware check of the diagnostics
/// page. Each part loads when its tab is first shown; the power values refresh while the tab is on screen.
/// </summary>
public sealed partial class HardwareDiagnosticsViewModel(IHardwareService service, IBatteryReportService battery, ICommandLog log) : ObservableObject, IDisposable
{
    private const int SpeedTestMB = 256;
    private static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(2);

    /// <summary>A sensor this hot (°C) is shown in red: the phone will slow down or already does.</summary>
    private const double HotCelsius = 45;

    private DeviceItemViewModel? _device;
    private CancellationTokenSource? _work = new();
    private CancellationTokenSource? _live;
    private HardwareTab _active = HardwareTab.None;

    public enum HardwareTab
    {
        None,
        Storage,
        Power,
        Hardware,
    }

    private string? Serial => _device?.Serial;

    public void SetDevice(DeviceItemViewModel? device)
    {
        _device = device;
        OnPropertyChanged(nameof(SpeedUnavailableText));
        OnPropertyChanged(nameof(CanRunSpeedTest));
        if (device?.Serial == _loadedSerial)
        {
            return;
        }

        _work?.Cancel();
        _work = new CancellationTokenSource();
        _loadedSerial = device?.Serial;
        Health = null;
        HealthLoaded = false;
        Speed = null;
        SpeedError = null;
        IsTesting = false;
        Live = null;
        Thermal = null;
        Charging = null;
        Accessories = null;
        AccessoriesError = null;
        Hardware = null;
        HardwareError = null;
        var active = _active;
        _active = HardwareTab.None;
        SetActive(active);
    }

    private string? _loadedSerial;

    public void SetActive(HardwareTab tab)
    {
        if (tab == _active)
        {
            return;
        }

        _active = tab;
        _live?.Cancel();
        _live = null;
        if (Serial is not { } serial)
        {
            return;
        }

        switch (tab)
        {
            case HardwareTab.Storage when !HealthLoaded:
                _ = LoadHealthAsync(serial);
                break;
            case HardwareTab.Power:
                _live = new CancellationTokenSource();
                _ = LiveLoopAsync(serial, _live.Token);
                if (Accessories is null && !IsLoadingAccessories)
                {
                    _ = LoadAccessoriesAsync(serial);
                }

                break;
            case HardwareTab.Hardware when Hardware is null && !IsLoadingHardware:
                _ = LoadHardwareAsync(serial);
                break;
        }
    }

    private static string F(CompositeFormat format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private string? Commands => Serial is { } serial ? CommandLogText.Format(log.GetEntries(serial), 8) : null;

    // ---- Storage ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StorageKindText), nameof(WearText), nameof(HasWear), nameof(WearUnavailable), nameof(IsWearWarning))]
    public partial StorageHealth? Health { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WearUnavailable))]
    public partial bool HealthLoaded { get; private set; }

    public string StorageKindText => Health?.Kind switch
    {
        StorageKind.Ufs => Strings.StorageKindUfs,
        StorageKind.Emmc => Strings.StorageKindEmmc,
        _ => Strings.StorageKindUnknown,
    };

    public bool HasWear => Health is { UsedPercent: not null } or { ReserveState: not null };

    public bool WearUnavailable => HealthLoaded && !HasWear;

    public bool IsWearWarning => Health is { UsedPercent: > 80 } or { ReserveState: >= 2 };

    public string? WearText
    {
        get
        {
            if (Health is not { } h || !HasWear)
            {
                return null;
            }

            var parts = new List<string>();
            if (h.UsedPercent is { } used)
            {
                parts.Add(used > 100 ? Strings.StorageWearExceeded : F(Formats.StorageWearUsed, used - 10, used));
            }

            if (h.ReserveState is { } reserve)
            {
                parts.Add(reserve switch
                {
                    1 => Strings.StorageReserveNormal,
                    2 => Strings.StorageReserveWarning,
                    _ => Strings.StorageReserveUrgent,
                });
            }

            return string.Join(Environment.NewLine, parts);
        }
    }

    private async Task LoadHealthAsync(string serial)
    {
        var token = _work!.Token;
        try
        {
            var health = await service.GetStorageHealthAsync(serial, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                Health = health;
                HealthLoaded = true;
            }
        }
#pragma warning disable CA1031 // The wear is extra information; the tab shows "not available".
        catch (Exception)
#pragma warning restore CA1031
        {
            HealthLoaded = !token.IsCancellationRequested;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpeed), nameof(WriteText), nameof(ReadText), nameof(StorageClassText), nameof(HasStorageClass))]
    public partial StorageSpeed? Speed { get; private set; }

    public bool HasSpeed => Speed is not null;

    public string WriteText => Speed is { } s ? F(Formats.StorageSpeedValue, s.WriteMBps) : "";

    public string ReadText => Speed switch
    {
        { ReadMBps: { } read } => F(Formats.StorageSpeedValue, read),
        null => "",
        _ => Strings.StorageSpeedReadUnavailable,
    };

    public bool HasStorageClass => Speed?.ReadMBps is not null;

    public string StorageClassText => Speed?.ReadMBps is { } read ? F(Formats.StorageSpeedClass, HardwareParsers.StorageClass(read)) : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunSpeedTest))]
    [NotifyCanExecuteChangedFor(nameof(RunSpeedTestCommand))]
    public partial bool IsTesting { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpeedError))]
    public partial UserError? SpeedError { get; private set; }

    public bool HasSpeedError => SpeedError is not null;

    /// <summary>Why the test can't run here (no companion in this build), or null.</summary>
    public string? SpeedUnavailableText => _device?.Feature(Features.StorageSpeedTest) is { IsEnabled: false } state ? state.Reason : null;

    public bool CanRunSpeedTest => !IsTesting && _device is { IsOk: true } && SpeedUnavailableText is null;

    [RelayCommand(CanExecute = nameof(CanRunSpeedTest))]
    private async Task RunSpeedTestAsync()
    {
        if (Serial is not { } serial)
        {
            return;
        }

        var token = _work!.Token;
        IsTesting = true;
        SpeedError = null;
        try
        {
            var speed = await service.RunSpeedTestAsync(serial, SpeedTestMB, token).ConfigureAwait(true);
            if (speed is null)
            {
                SpeedError = UserError.Plain(Strings.StorageSpeedNoSpace);
            }

            Speed = speed;
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Shown in the tab.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            SpeedError = UserError.From(Strings.StorageSpeedFailed, ex, Commands);
        }
        finally
        {
            IsTesting = false;
        }
    }

    // ---- Power ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLive), nameof(PowerStateText), nameof(CurrentText), nameof(VoltageText), nameof(WattsText), nameof(ChargerText), nameof(HasCharger))]
    public partial BatteryLive? Live { get; private set; }

    public bool HasLive => Live is not null;

    public string PowerStateText => Live?.Battery.Status switch
    {
        BatteryStatus.Charging => Strings.PowerCharging,
        BatteryStatus.Full => Strings.PowerFull,
        BatteryStatus.NotCharging => Strings.PowerNotCharging,
        _ => Strings.PowerOnBattery,
    };

    public string CurrentText => Live?.CurrentMilliamps is { } ma ? F(Formats.PowerMilliamps, ma) : Strings.PowerNotReported;

    public string VoltageText => Live?.Battery.VoltageMillivolts is { } mv ? F(Formats.PowerVolts, mv / 1000.0) : Strings.PowerNotReported;

    public string WattsText => Live?.Watts is { } w ? F(Formats.PowerWatts, w) : Strings.PowerNotReported;

    public string ChargerText => Live?.ChargerWatts is { } w ? F(Formats.PowerWatts, w) : "";

    public bool HasCharger => Live?.ChargerWatts is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Temperatures), nameof(HasTemperatures), nameof(ThrottleText), nameof(IsThrottling), nameof(HasThermal))]
    public partial ThermalInfo? Thermal { get; private set; }

    public bool HasThermal => Thermal is not null;

    public IReadOnlyList<TemperatureRowViewModel> Temperatures => Thermal?.Sensors.Select(t => new TemperatureRowViewModel(
        ThermalLabel(t.Kind), t.Name, F(Formats.PowerCelsius, t.Celsius), t.Celsius >= HotCelsius)).ToList() ?? [];

    public bool HasTemperatures => Temperatures.Count > 0;

    public bool IsThrottling => Thermal?.Status >= 2;

    public string ThrottleText => Thermal?.Status switch
    {
        null => Strings.PowerThrottleUnknown,
        0 => Strings.PowerThrottleNone,
        1 => Strings.PowerThrottleLight,
        2 or 3 => Strings.PowerThrottleModerate,
        _ => Strings.PowerThrottleCritical,
    };

    private static string ThermalLabel(ThermalKind kind) => kind switch
    {
        ThermalKind.Cpu => Strings.ThermalCpu,
        ThermalKind.Gpu => Strings.ThermalGpu,
        ThermalKind.Battery => Strings.ThermalBattery,
        ThermalKind.Skin => Strings.ThermalSkin,
        ThermalKind.UsbPort => Strings.ThermalUsb,
        ThermalKind.PowerAmplifier => Strings.ThermalModem,
        _ => Strings.ThermalOther,
    };

    private async Task LiveLoopAsync(string serial, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var live = await battery.GetLiveAsync(serial, token).ConfigureAwait(true);
                var thermal = await service.GetThermalAsync(serial, token).ConfigureAwait(true);
                var charging = await service.GetChargingAsync(serial, token).ConfigureAwait(true);
                if (!token.IsCancellationRequested)
                {
                    Live = live;
                    Thermal = thermal;
                    Charging = charging;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // A failed refresh keeps the last values; the next one tries again.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            try
            {
                await Task.Delay(LiveInterval, token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // ---- Charging details ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceText), nameof(UsbRoleText), nameof(HasUsbRole), nameof(UsbModeText), nameof(HasUsbMode),
        nameof(FastChargingText), nameof(HasFastCharging), nameof(ChargingAdvice), nameof(HasChargingAdvice))]
    public partial ChargingDetails? Charging { get; private set; }

    partial void OnLiveChanged(BatteryLive? value)
    {
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(HasUsbMode));
        OnPropertyChanged(nameof(ChargingAdvice));
        OnPropertyChanged(nameof(HasChargingAdvice));
    }

    public string SourceText => Live?.Battery.PowerSource switch
    {
        "AC" => Strings.ChargingSourceAc,
        "USB" => Strings.ChargingSourceUsb,
        "Wireless" => Strings.ChargingSourceWireless,
        "Dock" => Strings.ChargingSourceDock,
        _ when Charging?.Port is { PhoneSupplies: true } => Strings.ChargingSourceNoneSupplying,
        _ => Strings.ChargingSourceNone,
    };

    public bool HasUsbRole => Charging?.Port is { Connected: true };

    public string UsbRoleText => Charging?.Port switch
    {
        { PhoneSupplies: true, PhoneIsHost: true } => Strings.UsbRolePhoneHost,
        { PhoneSupplies: true } => Strings.UsbRolePhoneSupplies,
        { PhoneIsHost: true } => Strings.UsbRoleHostPowered,
        _ => Strings.UsbRolePhoneCharges,
    };

    public bool HasUsbMode => Charging?.Mode is { } mode && mode != UsbMode.Unknown && Live?.Battery.PowerSource == "USB";

    public string UsbModeText => Charging?.Mode switch
    {
        UsbMode.FileTransfer => Strings.UsbModeFiles,
        UsbMode.Photos => Strings.UsbModePhotos,
        UsbMode.Tethering => Strings.UsbModeTethering,
        UsbMode.Midi => Strings.UsbModeMidi,
        _ => Strings.UsbModeCharging,
    };

    public bool HasFastCharging => Charging?.FastChargingSetting is not null;

    public string FastChargingText => Charging?.FastChargingSetting == true ? Strings.FastChargingOn : Strings.FastChargingOff;

    /// <summary>One plain hint when something slows charging down, else null.</summary>
    public string? ChargingAdvice
    {
        get
        {
            if (Live is not { } live)
            {
                return null;
            }

            if (Charging?.Port is { PowerLimited: true })
            {
                return Strings.ChargingAdviceLimited;
            }

            if (Charging?.FastChargingSetting == false && live.Battery.PowerSource is "AC" or "USB")
            {
                return Strings.ChargingAdviceFastOff;
            }

            return live.Battery.PowerSource == "USB" && live.Battery.Status == BatteryStatus.Charging && live.ChargerWatts is null or < 7.5
                ? Strings.ChargingAdviceUsbSlow
                : null;
        }
    }

    public bool HasChargingAdvice => ChargingAdvice is not null;

    // ---- Accessories ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccessories), nameof(PairedDevices), nameof(HasPaired), nameof(BluetoothText), nameof(WiredText), nameof(UsbDevicesText), nameof(HasUsbDevices))]
    public partial AccessoryInfo? Accessories { get; private set; }

    public bool HasAccessories => Accessories is not null;

    [ObservableProperty]
    public partial bool IsLoadingAccessories { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccessoriesError))]
    public partial UserError? AccessoriesError { get; private set; }

    public bool HasAccessoriesError => AccessoriesError is not null;

    public IReadOnlyList<PairedDeviceViewModel> PairedDevices => Accessories?.Paired.Select(d => new PairedDeviceViewModel(
        d.Kind switch
        {
            BluetoothKind.Headphones => "🎧",
            BluetoothKind.Speaker => "🔊",
            BluetoothKind.Car => "🚗",
            BluetoothKind.Watch => "⌚",
            BluetoothKind.Computer => "💻",
            BluetoothKind.Phone => "📱",
            BluetoothKind.InputDevice => "⌨",
            _ => "•",
        },
        d.Name,
        d.Kind switch
        {
            BluetoothKind.Headphones => Strings.BluetoothHeadphones,
            BluetoothKind.Speaker => Strings.BluetoothSpeaker,
            BluetoothKind.Car => Strings.BluetoothCar,
            BluetoothKind.Watch => Strings.BluetoothWatch,
            BluetoothKind.Computer => Strings.BluetoothComputer,
            BluetoothKind.Phone => Strings.BluetoothPhone,
            BluetoothKind.InputDevice => Strings.BluetoothInput,
            _ => Strings.BluetoothOther,
        },
        d.Active)).ToList() ?? [];

    public bool HasPaired => Accessories is { Paired.Count: > 0 };

    public string BluetoothText => Accessories?.BluetoothOn switch
    {
        false => Strings.BluetoothOff,
        _ when HasPaired => F(Formats.BluetoothPaired, Accessories!.Paired.Count),
        _ => Strings.BluetoothNonePaired,
    };

    public string WiredText => Accessories switch
    {
        { WiredHeadset: true } => Strings.WiredHeadsetConnected,
        { UsbAudio: true } => Strings.UsbAudioConnected,
        _ => Strings.WiredNone,
    };

    public bool HasUsbDevices => Accessories is { UsbDevices.Count: > 0 };

    public string UsbDevicesText => Accessories is { UsbDevices: { Count: > 0 } list } ? string.Join(", ", list) : "";

    [RelayCommand]
    private Task ReloadAccessoriesAsync() => Serial is { } serial ? LoadAccessoriesAsync(serial) : Task.CompletedTask;

    private async Task LoadAccessoriesAsync(string serial)
    {
        var token = _work!.Token;
        IsLoadingAccessories = true;
        AccessoriesError = null;
        try
        {
            var accessories = await service.GetAccessoriesAsync(serial, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                Accessories = accessories;
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Shown in the tab.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            AccessoriesError = UserError.From(Strings.AccessoriesFailed, ex, Commands);
        }
        finally
        {
            IsLoadingAccessories = false;
        }
    }

    // ---- Hardware check ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HardwareGroups), nameof(HasHardware))]
    public partial HardwareInfo? Hardware { get; private set; }

    public bool HasHardware => Hardware is not null;

    [ObservableProperty]
    public partial bool IsLoadingHardware { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHardwareError))]
    public partial UserError? HardwareError { get; private set; }

    public bool HasHardwareError => HardwareError is not null;

    [RelayCommand]
    private Task ReloadHardwareAsync() => Serial is { } serial ? LoadHardwareAsync(serial) : Task.CompletedTask;

    private async Task LoadHardwareAsync(string serial)
    {
        var token = _work!.Token;
        IsLoadingHardware = true;
        HardwareError = null;
        try
        {
            var hardware = await service.GetHardwareAsync(serial, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested)
            {
                Hardware = hardware;
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Shown in the tab.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            HardwareError = UserError.From(Strings.HardwareFailed, ex, Commands);
        }
        finally
        {
            IsLoadingHardware = false;
        }
    }

    public IReadOnlyList<HardwareGroupViewModel> HardwareGroups => Hardware is { } h ? BuildGroups(h) : [];

    internal static IReadOnlyList<HardwareGroupViewModel> BuildGroups(HardwareInfo h)
    {
        bool Has(string feature) => h.Features.Contains(feature);
        HardwareRowViewModel Row(string label, bool present, string? value = null)
            => new(label, value ?? (present ? Strings.HardwarePresent : Strings.HardwareMissing), present);

        var groups = new List<HardwareGroupViewModel>();

        var screens = new List<HardwareRowViewModel>();
        for (var i = 0; i < h.Displays.Count; i++)
        {
            var d = h.Displays[i];
            var label = h.Displays.Count == 1 ? Strings.HardwareDisplay : F(Formats.HardwareDisplayNumber, i + 1);
            var value = d.MaxRefreshRate > 0
                ? F(Formats.HardwareDisplayValue, Math.Min(d.Width, d.Height), Math.Max(d.Width, d.Height), d.MaxRefreshRate)
                : F(Formats.HardwareDisplaySize, Math.Min(d.Width, d.Height), Math.Max(d.Width, d.Height));
            screens.Add(new HardwareRowViewModel(label, value, true));
        }

        if (screens.Count > 0)
        {
            groups.Add(new HardwareGroupViewModel(Strings.HardwareGroupDisplays, screens));
        }

        var cameras = new List<HardwareRowViewModel>();
        if (h.Cameras is { Count: > 0 } list)
        {
            foreach (var c in list.OrderBy(c => c.Front).ThenByDescending(c => c.Megapixels))
            {
                cameras.Add(new HardwareRowViewModel(c.Front ? Strings.HardwareCameraFront : Strings.HardwareCameraBack, F(Formats.HardwareMegapixels, c.Megapixels), true));
            }
        }
        else if (h.CameraCount is { } count)
        {
            cameras.Add(new HardwareRowViewModel(Strings.HardwareCameras, count.ToString(CultureInfo.CurrentCulture), count > 0));
        }

        cameras.Add(Row(Strings.HardwareFlash, Has("android.hardware.camera.flash")));
        groups.Add(new HardwareGroupViewModel(Strings.HardwareGroupCameras, cameras));

        var sensors = new List<HardwareRowViewModel>
        {
            Row(Strings.SensorAccelerometer, h.SensorTypes.Contains(1)),
            Row(Strings.SensorGyroscope, h.SensorTypes.Contains(4)),
            Row(Strings.SensorCompass, h.SensorTypes.Contains(2)),
            Row(Strings.SensorProximity, h.SensorTypes.Contains(8)),
            Row(Strings.SensorLight, h.SensorTypes.Contains(5)),
            Row(Strings.SensorBarometer, h.SensorTypes.Contains(6)),
            Row(Strings.SensorSteps, h.SensorTypes.Contains(19)),
        };
        if (h.SensorTypes.Contains(36))
        {
            sensors.Add(Row(Strings.SensorHinge, true));
        }

        if (h.SensorTypes.Contains(21))
        {
            sensors.Add(Row(Strings.SensorHeartRate, true));
        }

        groups.Add(new HardwareGroupViewModel(Strings.HardwareGroupSensors, sensors));

        groups.Add(new HardwareGroupViewModel(Strings.HardwareGroupSecurity,
        [
            Row(Strings.HardwareFingerprint, Has("android.hardware.fingerprint")),
            Row(Strings.HardwareFace, Has("android.hardware.biometrics.face")),
        ]));

        var telephony = Has("android.hardware.telephony");
        var connections = new List<HardwareRowViewModel>
        {
            Row(Strings.HardwareMobile, telephony),
        };
        if (telephony)
        {
            connections.Add(h.FiveG is { } fiveG ? Row(Strings.Hardware5G, fiveG) : new HardwareRowViewModel(Strings.Hardware5G, Strings.HardwareUnknown, false));
            connections.Add(Row(Strings.HardwareEsim, Has("android.hardware.telephony.euicc")));
        }

        var wifi = Has("android.hardware.wifi");
        connections.Add(Row(Strings.HardwareWifi, wifi, wifi && h.WifiStandards is { Count: > 0 } standards ? WifiText(standards) : null));
        connections.Add(Row(Strings.HardwareBluetooth, Has("android.hardware.bluetooth")));
        connections.Add(Row(Strings.HardwareNfc, Has("android.hardware.nfc")));
        connections.Add(Row(Strings.HardwareUsbHost, Has("android.hardware.usb.host")));
        if (Has("android.hardware.uwb"))
        {
            connections.Add(Row(Strings.HardwareUwb, true));
        }

        if (Has("android.hardware.consumerir"))
        {
            connections.Add(Row(Strings.HardwareInfrared, true));
        }

        groups.Add(new HardwareGroupViewModel(Strings.HardwareGroupConnections, connections));
        return groups;
    }

    /// <summary>The newest standard, as people know it ("Wi-Fi 6").</summary>
    private static string WifiText(IReadOnlyList<string> standards) => standards.Contains("11be") ? "Wi-Fi 7"
        : standards.Contains("11ax") ? "Wi-Fi 6"
        : standards.Contains("11ac") ? "Wi-Fi 5"
        : standards.Contains("11n") ? "Wi-Fi 4"
        : Strings.HardwarePresent;

    public void Dispose()
    {
        _live?.Cancel();
        _work?.Cancel();
    }
}
