using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// First start: downloads Google's platform-tools and starts the adb server, then starts the device
/// manager. Covers the pages while it isn't done; the sidebar (settings) stays usable.
/// </summary>
public sealed partial class SetupViewModel : ViewModelBase, IDisposable
{
    private readonly IAdbHost _host;
    private readonly IDeviceManager _devices;
    private readonly CrashHistoryCollector _crashHistory;
    private readonly CancellationTokenSource _shutdown = new();

    public SetupViewModel(IAdbHost host, IDeviceManager devices, CrashHistoryCollector crashHistory)
    {
        _host = host;
        _devices = devices;
        _crashHistory = crashHistory;
        _host.StateChanged += OnHostStateChanged;
    }

    /// <summary>Only while something is to be seen: the download, or a failure. A quick start stays invisible.</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    [ObservableProperty]
    public partial bool IsDownloading { get; private set; }

    /// <summary>0..100.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public string Title => HasError ? Strings.SetupFailedTitle : Strings.SetupDownloadTitle;

    [RelayCommand]
    public async Task StartAsync()
    {
        Error = null;
        OnPropertyChanged(nameof(Title));
        try
        {
            await _host.StartAsync(_shutdown.Token).ConfigureAwait(true);
            _crashHistory.Start(); // before the devices: those already attached are reported as added
            _devices.Start();
            IsVisible = false;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Every failure ends up in the UI with a retry button.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            IsDownloading = false;
            Error = UserError.From(Strings.SetupFailed, ex);
            OnPropertyChanged(nameof(Title));
            IsVisible = true;
        }
    }

    private void OnHostStateChanged(object? sender, EventArgs e)
        => Dispatcher.UIThread.Post(() =>
        {
            IsDownloading = _host.State == AdbHostState.DownloadingTools;
            Progress = _host.DownloadProgress * 100;
            if (IsDownloading)
            {
                IsVisible = true;
            }
        });

    public void Dispose()
    {
        _host.StateChanged -= OnHostStateChanged;
        _shutdown.Cancel();
        _shutdown.Dispose();
    }
}
