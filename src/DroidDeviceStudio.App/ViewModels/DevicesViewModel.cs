using System.Globalization;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DroidDeviceStudio.App.Settings;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Drivers;
using DroidDeviceStudio.Device;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>Attached devices for the sidebar switcher and the pages. Lives on the UI thread.</summary>
public sealed partial class DevicesViewModel : ViewModelBase, IDisposable
{
    /// <summary>Driver problems show up while plugging in; a short interval keeps the hint current.</summary>
    private static readonly TimeSpan DriverScanInterval = TimeSpan.FromSeconds(4);

    private readonly IDeviceManager _manager;
    private readonly IDeviceInfoService _info;
    private readonly IDevicePowerService _power;
    private readonly IScreenshotService _screenshots;
    private readonly IMirrorService _mirror;
    private readonly ICompanionService _companion;
    private readonly IUsbDeviceScanner _usb;
    private readonly ICommandLog _log;
    private readonly AppSettings _settings;
    private readonly IReadOnlyList<IDriverInstaller> _installers;
    private readonly ILogger<DevicesViewModel> _logger;
    private readonly DispatcherTimer _driverTimer;
    private bool _scanning;
    private bool _scannedOnce;

    public DevicesViewModel(IDeviceManager manager, IDeviceInfoService info, IDevicePowerService power, IScreenshotService screenshots, IMirrorService mirror, ICompanionService companion, IUsbDeviceScanner usb, ICommandLog log, AppSettings settings,
        IEnumerable<IDriverInstaller> installers, ILogger<DevicesViewModel> logger)
    {
        _installers = [.. installers];
        _logger = logger;
        _settings = settings;
        _settings.PropertyChanged += OnSettingsChanged;
        _manager = manager;
        _info = info;
        _power = power;
        _screenshots = screenshots;
        _mirror = mirror;
        _companion = companion;
        _usb = usb;
        _log = log;

        // Subscribe first, then load the snapshot: events in between are merged by serial.
        _manager.DeviceChanged += OnDeviceChanged;
        foreach (var device in _manager.Devices)
        {
            Upsert(device);
        }

        _driverTimer = new DispatcherTimer { Interval = DriverScanInterval };
        _driverTimer.Tick += async (_, _) => await ScanDriversAsync().ConfigureAwait(true);
        _driverTimer.Start();
        _ = ScanDriversAsync();
    }

    public ObservableCollection<DeviceItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial DeviceItemViewModel? Selected { get; set; }

    public bool HasDevices => Items.Count > 0;

    public bool HasSelection => Selected is not null;

    /// <summary>Android devices on USB whose driver is missing or broken (they never show up in adb).</summary>
    public ObservableCollection<DriverIssueViewModel> DriverIssues { get; } = [];

    public bool HasDriverIssues => DriverIssues.Count > 0;

    // Expert mode adds the maintenance restarts (recovery, bootloader, download).
    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.ExpertMode))
        {
            foreach (var item in Items)
            {
                item.ExpertMode = _settings.ExpertMode;
            }
        }
    }

    public void Dispose()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _driverTimer.Stop();
        _manager.DeviceChanged -= OnDeviceChanged;
    }

    private async Task ScanDriversAsync()
    {
        if (_scanning)
        {
            return;
        }

        _scanning = true;
        try
        {
            var nodes = await Task.Run(_usb.Scan).ConfigureAwait(true);
            var issues = DriverCheck.Evaluate(nodes);
            var keys = issues.Select(Key).ToList();
            // The first scan is always logged, so a support log shows "0 issues" too.
            if (!_scannedOnce || !keys.SequenceEqual(DriverIssues.Select(d => Key(d.Issue))))
            {
                // Keep view models whose issue is still there: an installation in progress keeps its state.
                var kept = DriverIssues.ToDictionary(d => Key(d.Issue));
                DriverIssues.Clear();
                foreach (var issue in issues)
                {
                    DriverIssues.Add(kept.TryGetValue(Key(issue), out var existing)
                        ? existing
                        : new DriverIssueViewModel(issue, _installers.FirstOrDefault(i => i.CanInstall(issue)), _logger));
                }

                // Vendor, problem and code only: the description can be the user's device name.
                var summary = string.Join(", ", issues.Select(i => $"{i.Vendor} {i.VendorId:X4} {i.Problem} {i.ProblemCode}"));
                var adbInterfaces = nodes.Count(n => n.IsAdbInterface);
                var usable = nodes.Count(n => n.IsAdbInterface && n.HasAdbDeviceInterface);
                LogDriverIssues(issues.Count, summary, adbInterfaces, usable);
                OnPropertyChanged(nameof(HasDriverIssues));
                _scannedOnce = true;
            }
        }
#pragma warning disable CA1031 // A failed scan only means no hint this round.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogDriverScanFailed(ex.GetType().Name);
        }
        finally
        {
            _scanning = false;
        }
    }

    // Raised on the device manager loop; never block it.
    private void OnDeviceChanged(object? sender, DeviceChangedEventArgs e)
        => Dispatcher.UIThread.Post(() =>
        {
            if (e.Kind == DeviceChangeKind.Removed)
            {
                Remove(e.Device.Serial);
            }
            else
            {
                Upsert(e.Device);
            }
        });

    private void Upsert(DeviceSnapshot snapshot)
    {
        var existing = Items.FirstOrDefault(i => i.Serial == snapshot.Serial);
        if (existing is not null)
        {
            existing.Snapshot = snapshot;
            _ = NameFromUsbAsync(existing);
            return;
        }

        var item = new DeviceItemViewModel(snapshot, _info, _power, _screenshots, _mirror, _settings, _log, () => _manager.Refresh(snapshot.Serial), _settings.ExpertMode, _companion.IsAvailable);
        Items.Add(item);
        Selected ??= item;
        OnPropertyChanged(nameof(HasDevices));
        _ = NameFromUsbAsync(item);
    }

    /// <summary>A phone adb doesn't know yet (no model): name it from what Windows knows about the USB device.</summary>
    private async Task NameFromUsbAsync(DeviceItemViewModel item)
    {
        var serial = item.Serial;
        // Over Wi-Fi the serial is an address, and a known model needs no help.
        if (item.UsbName is not null || item.Snapshot.DisplayName is not null || serial.Contains(':', StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var nodes = await Task.Run(_usb.Scan).ConfigureAwait(true);
            var (vendor, product) = DriverCheck.FindByUsbSerial(nodes, serial);
            item.UsbName = UsbDisplayName(vendor, product);
        }
#pragma warning disable CA1031 // Only a nicer name; without it the page says "Unknown device".
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>"Google Pixel 7"; without a telling product name "Samsung device"; without both null.</summary>
    internal static string? UsbDisplayName(string? vendor, string? product)
    {
        if (product is null)
        {
            return vendor is null ? null : string.Format(CultureInfo.CurrentCulture, Formats.DeviceFromVendor, vendor);
        }

        return vendor is null || product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : $"{vendor} {product}";
    }

    private void Remove(string serial)
    {
        var existing = Items.FirstOrDefault(i => i.Serial == serial);
        if (existing is null)
        {
            return;
        }

        existing.Dispose();
        Items.Remove(existing);
        if (Selected == existing)
        {
            Selected = Items.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasDevices));
    }

    private static (string, ushort, DriverProblem, int, string?) Key(DriverIssue issue)
        => (issue.Vendor, issue.VendorId, issue.Problem, issue.ProblemCode, issue.Description);

    [LoggerMessage(Level = LogLevel.Information, Message = "Driver check: {Count} issue(s) [{Issues}], ADB interfaces: {AdbInterfaces} ({Usable} usable by adb)")]
    private partial void LogDriverIssues(int count, string issues, int adbInterfaces, int usable);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Driver scan failed: {Error}")]
    private partial void LogDriverScanFailed(string error);
}
