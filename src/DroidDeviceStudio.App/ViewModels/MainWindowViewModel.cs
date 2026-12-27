using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>Sidebar order. The navigation ListBox in MainWindow.axaml uses the same order.</summary>
public enum AppPage
{
    Start,
    Device,
    Apps,
    Debloat,
    Media,
    Contacts,
    Messages,
    Backup,
    Transfer,
    Files,
    Storage,
    Location,
    Diagnostics,
    Settings,
}

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly Dictionary<AppPage, PageViewModel> _pages;

    public MainWindowViewModel(DevicesViewModel devices, SetupViewModel setup, AppsPageViewModel apps, DebloatPageViewModel debloat, MediaPageViewModel media, ContactsPageViewModel contacts, MessagesPageViewModel messages, BackupPageViewModel backup, TransferPageViewModel transfer, FilesPageViewModel files, DiagnosticsPageViewModel diagnostics, StorageBreakdownViewModel storage, LocationPageViewModel location, SettingsPageViewModel settings, UpdatesViewModel updates, WirelessViewModel wireless, IWirelessService wirelessService, WipeViewModel wipe, CrashNoticeViewModel crashNotice)
    {
        Updates = updates;
        Wireless = wireless;
        Wipe = wipe;
        Devices = devices;
        Setup = setup;
        _pages = new()
        {
            [AppPage.Start] = new StartPageViewModel(Navigate, devices, crashNotice),
            [AppPage.Device] = new DevicePageViewModel(devices, wirelessService, () => Navigate(AppPage.Storage), tab =>
            {
                diagnostics.SelectedTab = tab;
                Navigate(AppPage.Diagnostics);
            }, device => wipe.Open(device, () => Navigate(AppPage.Backup))),
            [AppPage.Apps] = apps,
            [AppPage.Debloat] = debloat,
            [AppPage.Media] = media,
            [AppPage.Contacts] = contacts,
            [AppPage.Messages] = messages,
            [AppPage.Backup] = backup,
            [AppPage.Transfer] = transfer,
            [AppPage.Files] = files,
            [AppPage.Storage] = new StoragePageViewModel(devices, storage),
            [AppPage.Location] = location,
            [AppPage.Diagnostics] = diagnostics,
            [AppPage.Settings] = settings,
        };
        CurrentPage = _pages[AppPage.Start];

        // Storage page rows lead to the folder or app.
        storage.OpenFolder = path =>
        {
            Navigate(AppPage.Files);
            files.ShowFolder(path);
        };
        storage.OpenApp = package =>
        {
            Navigate(AppPage.Apps);
            apps.ShowApp(package);
        };
    }

    public DevicesViewModel Devices { get; }

    /// <summary>Covers the pages while the tools are downloaded or adb failed to start.</summary>
    public SetupViewModel Setup { get; }

    public UpdatesViewModel Updates { get; }

    /// <summary>"Connect over Wi-Fi", over the pages.</summary>
    public WirelessViewModel Wireless { get; }

    /// <summary>"Erase device", over the pages.</summary>
    public WipeViewModel Wipe { get; }

    /// <summary>Sidebar "Update available" opens the settings page.</summary>
    [RelayCommand]
    private void ShowUpdates() => Navigate(AppPage.Settings);

    [ObservableProperty]
    public partial int SelectedPageIndex { get; set; }

    [ObservableProperty]
    public partial PageViewModel CurrentPage { get; private set; }

    /// <summary>Selecting a device in the sidebar opens its page.</summary>
    [RelayCommand]
    private void ShowDevice() => Navigate(AppPage.Device);

    /// <summary>Going anywhere closes the Wi-Fi and erase panels.</summary>
    private void Navigate(AppPage page)
    {
        CloseWireless();
        SelectedPageIndex = (int)page;
    }

    private void CloseWireless()
    {
        if (Wireless.IsOpen)
        {
            Wireless.CloseCommand.Execute(null);
        }

        if (Wipe.IsOpen)
        {
            Wipe.CloseCommand.Execute(null);
        }
    }

    partial void OnSelectedPageIndexChanged(int value)
    {
        CloseWireless();
        if (Enum.IsDefined((AppPage)value))
        {
            var next = _pages[(AppPage)value];
            if (next != CurrentPage)
            {
                CurrentPage.OnNavigatedFrom();
                CurrentPage = next;
                next.OnNavigatedTo();
            }
        }
    }
}

public abstract class PageViewModel : ViewModelBase
{
    public virtual void OnNavigatedTo()
    {
    }

    public virtual void OnNavigatedFrom()
    {
    }
}

/// <summary>"What would you like to do?" plus the connection assistant while no device is ready.</summary>
public sealed partial class StartPageViewModel(Action<AppPage> navigate, DevicesViewModel devices, CrashNoticeViewModel crashNotice) : PageViewModel
{
    public DevicesViewModel Devices { get; } = devices;

    /// <summary>After a crash of this app: the offer to send the report.</summary>
    public CrashNoticeViewModel CrashNotice { get; } = crashNotice;

    [RelayCommand]
    private void Open(AppPage page) => navigate(page);
}

public sealed partial class DevicePageViewModel(DevicesViewModel devices, IWirelessService wireless, Action openStorage, Action<int> openDiagnostics, Action<DeviceItemViewModel> openWipe) : PageViewModel
{
    public DevicesViewModel Devices { get; } = devices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisconnectError))]
    public partial UserError? DisconnectError { get; private set; }

    public bool HasDisconnectError => DisconnectError is not null;

    /// <summary>Wireless devices: end the WLAN connection (the phone stays paired).</summary>
    [RelayCommand]
    private async Task DisconnectAsync(DeviceItemViewModel device)
    {
        DisconnectError = null;
        try
        {
            await wireless.DisconnectAsync(device.Serial, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DisconnectError = UserError.From(Strings.WirelessDisconnectFailed, ex);
        }
    }

    /// <summary>The storage card's "What uses the space" button: the storage page.</summary>
    [RelayCommand]
    private void OpenStorage() => openStorage();

    /// <summary>The battery card's "Battery report" button: the diagnostics page, battery tab.</summary>
    [RelayCommand]
    private void OpenBatteryReport() => openDiagnostics(DiagnosticsPageViewModel.BatteryTab);

    /// <summary>"Erase device …" next to the restart buttons: opens the window with the warnings and the confirmation.</summary>
    [RelayCommand]
    private void OpenWipe(DeviceItemViewModel device) => openWipe(device);

    /// <summary>Expert mode: "All device details" below the device information.</summary>
    [RelayCommand]
    private void OpenDeviceDetails() => openDiagnostics(DiagnosticsPageViewModel.DetailsTab);
}
