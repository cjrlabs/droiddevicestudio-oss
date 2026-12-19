using System.ComponentModel;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// The "Storage" page: what fills the selected device and how to make space. Measures as soon as the page is shown
/// (a few seconds); the device page keeps only the short used/free summary.
/// </summary>
public sealed class StoragePageViewModel : PageViewModel
{
    private DeviceItemViewModel? _watched;
    private bool _active;

    public StoragePageViewModel(DevicesViewModel devices, StorageBreakdownViewModel storage)
    {
        Devices = devices;
        Storage = storage;
        devices.PropertyChanged += OnDevicesChanged;
        Watch(devices.Selected);
    }

    public DevicesViewModel Devices { get; }

    public StorageBreakdownViewModel Storage { get; }

    /// <summary>The selected device, once it is ready.</summary>
    public DeviceItemViewModel? Device => Devices.Selected is { IsOk: true } device ? device : null;

    public bool HasDevice => Device is not null;

    public override void OnNavigatedTo()
    {
        _active = true;
        Storage.AnalyzeIfNeeded();
    }

    public override void OnNavigatedFrom() => _active = false;

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Watch(Devices.Selected);
        }
    }

    private void Watch(DeviceItemViewModel? device)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _watched = device;
        if (device is not null)
        {
            device.PropertyChanged += OnDeviceChanged;
        }

        Update();
    }

    /// <summary>A device that becomes ready while the page is open is measured right away.</summary>
    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        OnPropertyChanged(nameof(Device));
        OnPropertyChanged(nameof(HasDevice));
        if (_active)
        {
            Storage.AnalyzeIfNeeded();
        }
    }
}
