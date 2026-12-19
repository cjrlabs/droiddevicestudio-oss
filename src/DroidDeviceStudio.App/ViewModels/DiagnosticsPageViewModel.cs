using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DroidDeviceStudio.App.Settings;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>Crash reports, live log, battery report and (expert mode) all device details of the selected device.</summary>
public sealed partial class DiagnosticsPageViewModel : PageViewModel, IDisposable
{
    public DiagnosticsPageViewModel(DevicesViewModel devices, LiveLogViewModel log, CrashReportsViewModel crashes, BatteryReportViewModel battery, HardwareDiagnosticsViewModel hardware, DeviceDumpViewModel dump, AppSettings settings)
    {
        Hardware = hardware;
        Dump = dump;
        _settings = settings;
        settings.PropertyChanged += OnSettingsChanged;
        Battery = battery;
        Devices = devices;
        Log = log;
        Crashes = crashes;
        devices.PropertyChanged += OnDevicesChanged;
    }

    public DevicesViewModel Devices { get; }

    public LiveLogViewModel Log { get; }

    public CrashReportsViewModel Crashes { get; }

    public BatteryReportViewModel Battery { get; }

    public const int BatteryTab = 2;

    public const int StorageTab = 3;

    public const int PowerTab = 4;

    public const int HardwareTab = 5;

    public const int DetailsTab = 6;

    /// <summary>Storage, power and hardware check.</summary>
    public HardwareDiagnosticsViewModel Hardware { get; }

    public DeviceDumpViewModel Dump { get; }

    private readonly AppSettings _settings;

    /// <summary>The device details tab is an expert tool.</summary>
    public bool ShowDetailsTab => _settings.ExpertMode;

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.ExpertMode))
        {
            if (!_settings.ExpertMode && SelectedTab == DetailsTab)
            {
                SelectedTab = 0;
            }

            OnPropertyChanged(nameof(ShowDetailsTab));
        }
    }

    /// <summary>0 = crash reports (the common question "why does my app crash?"), 1 = live log, 2 = battery, 3 = storage, 4 = power, 5 = hardware, 6 = device details (expert mode).</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    public bool HasReadyDevice => Devices.Selected?.IsOk == true;

    private string? ReadySerial => HasReadyDevice ? Devices.Selected!.Serial : null;

    private bool _shown;

    /// <summary>The live log only streams while its tab is on screen (a chatty device costs CPU and adb bandwidth).</summary>
    private void UpdateLogActive()
    {
        Log.SetActive(_shown && SelectedTab == 1);
        Battery.SetActive(_shown && SelectedTab == BatteryTab && HasReadyDevice);
        Dump.SetActive(_shown && SelectedTab == DetailsTab && HasReadyDevice && ShowDetailsTab);
        Hardware.SetActive(!_shown || !HasReadyDevice ? HardwareDiagnosticsViewModel.HardwareTab.None : SelectedTab switch
        {
            StorageTab => HardwareDiagnosticsViewModel.HardwareTab.Storage,
            PowerTab => HardwareDiagnosticsViewModel.HardwareTab.Power,
            HardwareTab => HardwareDiagnosticsViewModel.HardwareTab.Hardware,
            _ => HardwareDiagnosticsViewModel.HardwareTab.None,
        });
    }

    partial void OnSelectedTabChanged(int value) => UpdateLogActive();

    public override void OnNavigatedFrom()
    {
        _shown = false;
        UpdateLogActive();
    }

    public override void OnNavigatedTo()
    {
        _shown = true;
        Sync();
        UpdateLogActive();
        if (Crashes.Serial is not null && !Crashes.IsLoaded && !Crashes.IsLoading)
        {
            Crashes.LoadCommand.Execute(null);
        }
    }

    private DeviceItemViewModel? _watched;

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

    // The log and the reports follow the selected device, and stop when it isn't ready anymore.
    private void Sync()
    {
        if (_watched != Devices.Selected)
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnDeviceChanged;
            }

            _watched = Devices.Selected;
            if (_watched is not null)
            {
                _watched.PropertyChanged += OnDeviceChanged;
            }
        }

        // A device that is restarting keeps its log on screen; it just stops streaming.
        if (ReadySerial is { } serial)
        {
            Log.SetDevice(serial);
            Log.SetReady(true);
            Crashes.SetDevice(serial);
            Battery.SetDevice(Devices.Selected);
            Dump.SetDevice(Devices.Selected);
            Hardware.SetDevice(Devices.Selected);
        }
        else if (Devices.Selected is null)
        {
            // A restart makes adb drop the device for a moment. The log keeps its lines and waits: the same device
            // coming back continues it, another device replaces it (SetDevice).
            Log.SetReady(false);
            Crashes.SetDevice(null);
            Battery.SetDevice(null);
            Dump.SetDevice(null);
            Hardware.SetDevice(null);
        }
        else
        {
            // Restarting or reconnecting: the log waits and continues once the device is ready again.
            Log.SetReady(false);
        }

        OnPropertyChanged(nameof(HasReadyDevice));
        UpdateLogActive();
    }

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        Battery.Dispose();
        Dump.Dispose();
        Hardware.Dispose();
        _settings.PropertyChanged -= OnSettingsChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }
    }
}
