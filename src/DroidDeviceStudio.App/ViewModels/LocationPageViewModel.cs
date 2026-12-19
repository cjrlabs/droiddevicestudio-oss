using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.Settings;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Location;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// "Location": the phone reports a position chosen on the PC instead of its real one (through the companion app as
/// Android's mock location provider). No map: the user pastes coordinates or a link from a map in the browser.
/// </summary>
public sealed partial class LocationPageViewModel : PageViewModel, IDisposable
{
    private readonly ICompanionService _companion;
    private readonly AppSettings _settings;
    private readonly ICommandLog _log;
    private DeviceItemViewModel? _watched;
    private string? _readSerial;
    private bool _active;
    private CancellationTokenSource? _read;

    public LocationPageViewModel(DevicesViewModel devices, ICompanionService companion, AppSettings settings, ICommandLog log)
    {
        Devices = devices;
        _companion = companion;
        _settings = settings;
        _log = log;
        devices.PropertyChanged += OnDevicesChanged;
        Watch(devices.Selected);
        LoadRecent();
    }

    public DevicesViewModel Devices { get; }

    private DeviceItemViewModel? Device => Devices.Selected;

    // ---- Availability ----

    public string? UnavailableText => Device is not { IsOk: true } device
        ? Strings.LocationNeedDevice
        : device.Feature(Features.VirtualLocation) is { IsEnabled: false } state ? state.Reason ?? Strings.LocationNeedDevice : null;

    public bool IsUnavailable => UnavailableText is not null;

    public bool IsAvailable => !IsUnavailable;

    // ---- Input ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Parsed), nameof(PreviewText), nameof(HasPreview), nameof(InputProblem), nameof(HasInputProblem))]
    [NotifyCanExecuteChangedFor(nameof(SetCommand))]
    public partial string? InputText { get; set; }

    public GeoPoint? Parsed => GeoInput.Parse(InputText);

    /// <summary>What was understood, so a typo shows before the phone moves.</summary>
    public string? PreviewText => Parsed is { } point ? string.Format(CultureInfo.CurrentCulture, Formats.LocationPreview, point.ToInvariantString()) : null;

    public bool HasPreview => PreviewText is not null;

    public string? InputProblem => !string.IsNullOrWhiteSpace(InputText) && Parsed is null ? Strings.LocationInputInvalid : null;

    public bool HasInputProblem => InputProblem is not null;

    // ---- State on the phone ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(ActiveText), nameof(ActiveMapUrl))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    public partial GeoPoint? ActivePoint { get; private set; }

    public bool IsActive => ActivePoint is not null;

    public string? ActiveText => ActivePoint is { } point ? string.Format(CultureInfo.CurrentCulture, Formats.LocationActive, point.ToInvariantString()) : null;

    private string? ActiveMapUrl => ActivePoint is { } point ? MapUrl(point) : null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetCommand), nameof(StopCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    private bool CanSet() => Parsed is not null && !IsBusy && IsAvailable;

    [RelayCommand(CanExecute = nameof(CanSet))]
    private Task SetAsync() => ApplyAsync(Parsed!.Value);

    [RelayCommand]
    private Task UseRecentAsync(RecentLocationViewModel recent) => ApplyAsync(recent.Point);

    private async Task ApplyAsync(GeoPoint point)
    {
        if (Device is not { IsOk: true } device || IsBusy)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        try
        {
            var state = await _companion.SetLocationAsync(device.Serial, point, CancellationToken.None).ConfigureAwait(true);
            if (state.Active)
            {
                ActivePoint = state.Point;
                Remember(point);
                InputText = null;
            }
            else
            {
                ActivePoint = null;
                Error = UserError.From(state.Error == MockLocationError.NotAllowed ? Strings.LocationNotAllowed : Strings.LocationFailed,
                    new InvalidOperationException(state.Error.ToString()), CommandLogText.Format(_log.GetEntries(device.Serial), 8));
            }
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.LocationFailed, ex, CommandLogText.Format(_log.GetEntries(device.Serial), 8));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanStop() => IsActive && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        if (Device is not { } device)
        {
            return;
        }

        IsBusy = true;
        Error = null;
        try
        {
            await _companion.StopLocationAsync(device.Serial, CancellationToken.None).ConfigureAwait(true);
            ActivePoint = null;
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.LocationStopFailed, ex, CommandLogText.Format(_log.GetEntries(device.Serial), 8));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Maps in the browser: to find a place and to check one ----

    [RelayCommand]
    private static void OpenGoogleMaps() => UrlLauncher.Open("https://www.google.com/maps");

    [RelayCommand]
    private static void OpenOpenStreetMap() => UrlLauncher.Open("https://www.openstreetmap.org");

    [RelayCommand]
    private void ShowActiveOnMap()
    {
        if (ActiveMapUrl is { } url)
        {
            UrlLauncher.Open(url);
        }
    }

    [RelayCommand]
    private static void ShowOnMap(RecentLocationViewModel recent) => UrlLauncher.Open(MapUrl(recent.Point));

    internal static string MapUrl(GeoPoint point)
    {
        var lat = point.Latitude.ToString("0.######", CultureInfo.InvariantCulture);
        var lon = point.Longitude.ToString("0.######", CultureInfo.InvariantCulture);
        return $"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=16/{lat}/{lon}";
    }

    // ---- Recently used (on this PC) ----

    public ObservableCollection<RecentLocationViewModel> Recent { get; } = [];

    public bool HasRecent => Recent.Count > 0;

    [RelayCommand]
    private void ForgetRecent(RecentLocationViewModel recent)
    {
        _settings.RecentLocations = [.. _settings.RecentLocations.Where(p => p != recent.Point)];
        LoadRecent();
    }

    private void Remember(GeoPoint point)
    {
        _settings.RecentLocations = [point, .. _settings.RecentLocations.Where(p => p != point)];
        LoadRecent();
    }

    private void LoadRecent()
    {
        Recent.Clear();
        foreach (var point in _settings.RecentLocations)
        {
            Recent.Add(new RecentLocationViewModel(point));
        }

        OnPropertyChanged(nameof(HasRecent));
    }

    // ---- Following the selected device ----

    public override void OnNavigatedTo()
    {
        _active = true;
        _readSerial = null;
        Update();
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

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            Update();
        }
    }

    private void Update()
    {
        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(IsAvailable));
        SetCommand.NotifyCanExecuteChanged();

        var serial = IsAvailable ? Device!.Serial : null;
        if (serial != _readSerial)
        {
            ActivePoint = null;
            Error = null;
            _readSerial = serial;
            if (serial is not null && _active)
            {
                _ = ReadStateAsync(serial);
            }
        }
    }

    /// <summary>A location set in an earlier session (or from another PC) is still on: show it with "Back to real".</summary>
    private async Task ReadStateAsync(string serial)
    {
        _read?.Cancel();
        _read?.Dispose();
        _read = new CancellationTokenSource();
        var token = _read.Token;
        try
        {
            var state = await _companion.GetLocationAsync(serial, token).ConfigureAwait(true);
            if (serial == _readSerial && !IsBusy)
            {
                ActivePoint = state.Active ? state.Point : null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Only the status line; setting a location still works.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public void Dispose()
    {
        Devices.PropertyChanged -= OnDevicesChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _read?.Cancel();
        _read?.Dispose();
    }
}

public sealed class RecentLocationViewModel(GeoPoint point)
{
    public GeoPoint Point { get; } = point;

    public string Text => Point.ToInvariantString();
}
