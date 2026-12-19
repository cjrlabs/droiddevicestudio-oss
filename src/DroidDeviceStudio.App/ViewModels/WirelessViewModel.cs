using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// "Connect over Wi-Fi", over the pages (the sidebar stays visible, so the new device can be seen arriving). Three ways:
/// scan a QR code (Android 11+), type the pairing code, or switch a phone on the cable to WLAN (any Android).
/// </summary>
public sealed partial class WirelessViewModel : ObservableObject, IDisposable
{
    private readonly IWirelessService _service;
    private readonly DevicesViewModel _devices;
    private readonly ICommandLog _log;
    private CancellationTokenSource? _run;

    public WirelessViewModel(IWirelessService service, DevicesViewModel devices, ICommandLog log)
    {
        _service = service;
        _devices = devices;
        _log = log;
    }

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [RelayCommand]
    private void Open()
    {
        IsOpen = true;
        UseCode = false;
        UsbMessage = null;
        UsbError = null;
        StartQr();
    }

    [RelayCommand]
    private void Close()
    {
        Stop();
        IsOpen = false;
    }

    // ---- QR code / pairing code ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseQr))]
    public partial bool UseCode { get; private set; }

    public bool UseQr => !UseCode;

    [ObservableProperty]
    public partial string? QrText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsWorking), nameof(IsDone), nameof(CanPairWithCode))]
    [NotifyCanExecuteChangedFor(nameof(PairWithCodeCommand))]
    public partial WirelessState State { get; private set; }

    public string StatusText => State switch
    {
        WirelessState.Waiting => Strings.WirelessWaiting,
        WirelessState.Pairing => Strings.WirelessPairing,
        WirelessState.Connecting => Strings.WirelessConnecting,
        WirelessState.Done => Strings.WirelessDone,
        _ => "",
    };

    public bool IsWorking => State is WirelessState.Waiting or WirelessState.Pairing or WirelessState.Connecting;

    public bool IsDone => State == WirelessState.Done;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [RelayCommand]
    private void ShowCode()
    {
        Stop();
        UseCode = true;
        State = WirelessState.Idle;
        Error = null;
    }

    [RelayCommand]
    private void ShowQr()
    {
        UseCode = false;
        StartQr();
    }

    /// <summary>A new code each time: the password is only good for one pairing.</summary>
    [RelayCommand]
    private void StartQr()
    {
        var name = WirelessAdbParsers.NewServiceName();
        var password = WirelessAdbParsers.NewPassword();
        QrText = WirelessAdbParsers.QrContent(name, password);
        Run(WirelessState.Waiting, (progress, token) => _service.PairWithQrAsync(name, password, progress, token));
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairWithCodeCommand))]
    [NotifyPropertyChangedFor(nameof(CanPairWithCode))]
    public partial string? CodeAddress { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairWithCodeCommand))]
    [NotifyPropertyChangedFor(nameof(CanPairWithCode))]
    public partial string? PairingCode { get; set; }

    public bool CanPairWithCode => !IsWorking
        && WirelessAdbParsers.SplitAddress(CodeAddress?.Trim() ?? "") is not null
        && PairingCode?.Trim() is { Length: 6 } code && code.All(char.IsAsciiDigit);

    [RelayCommand(CanExecute = nameof(CanPairWithCode))]
    private void PairWithCode()
    {
        var address = CodeAddress!.Trim();
        var code = PairingCode!.Trim();
        Run(WirelessState.Pairing, (progress, token) => _service.PairWithCodeAsync(address, code, progress, token));
    }

    private void Run(WirelessState first, Func<IProgress<WirelessStage>, CancellationToken, Task<string>> pair)
    {
        Stop();
        var run = new CancellationTokenSource();
        _run = run;
        Error = null;
        State = first;
        _ = RunAsync(run, pair);
    }

    private async Task RunAsync(CancellationTokenSource run, Func<IProgress<WirelessStage>, CancellationToken, Task<string>> pair)
    {
        var progress = new Progress<WirelessStage>(stage =>
        {
            if (ReferenceEquals(_run, run))
            {
                State = stage switch
                {
                    WirelessStage.WaitingForPhone => WirelessState.Waiting,
                    WirelessStage.Pairing => WirelessState.Pairing,
                    _ => WirelessState.Connecting,
                };
            }
        });
        try
        {
            await pair(progress, run.Token).ConfigureAwait(true);
            if (ReferenceEquals(_run, run))
            {
                State = WirelessState.Done;
                PairingCode = null;
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown in the panel.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (ReferenceEquals(_run, run))
            {
                State = WirelessState.Idle;
                Error = UserError.From(MessageFor(ex), ex, CommandLogText.Format(_log.GetEntries(null), 6));
            }
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
            }

            run.Dispose();
        }
    }

    private static string MessageFor(Exception ex) => ex is WirelessException w
        ? w.Outcome switch
        {
            PairOutcome.WrongCode => Strings.WirelessWrongCode,
            PairOutcome.Unreachable => Strings.WirelessUnreachable,
            _ => Strings.WirelessFailed,
        }
        : Strings.WirelessFailed;

    private void Stop()
    {
        _run?.Cancel();
        _run = null;
        if (IsWorking)
        {
            State = WirelessState.Idle;
        }
    }

    // ---- Phone on the cable: switch to WLAN ----

    /// <summary>All devices; the panel shows a button for those that are ready on the cable (<see cref="DeviceItemViewModel.CanSwitchToWifi"/>).</summary>
    public ObservableCollection<DeviceItemViewModel> Devices => _devices.Items;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUsbIdle))]
    public partial bool IsSwitching { get; private set; }

    public bool IsUsbIdle => !IsSwitching;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUsbMessage))]
    public partial string? UsbMessage { get; private set; }

    public bool HasUsbMessage => UsbMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUsbError))]
    public partial UserError? UsbError { get; private set; }

    public bool HasUsbError => UsbError is not null;

    [RelayCommand]
    private async Task SwitchToWifiAsync(DeviceItemViewModel device)
    {
        IsSwitching = true;
        UsbMessage = null;
        UsbError = null;
        try
        {
            var address = await _service.SwitchToWifiAsync(device.Serial, CancellationToken.None).ConfigureAwait(true);
            if (address is null)
            {
                UsbError = UserError.Plain(Strings.WirelessUsbNoWifi);
            }
            else
            {
                UsbMessage = string.Format(CultureInfo.CurrentCulture, Formats.WirelessUsbDone, device.Title);
            }
        }
#pragma warning disable CA1031 // Shown in the panel.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            UsbError = UserError.From(ex is WirelessException { Outcome: PairOutcome.Unreachable } ? Strings.WirelessUnreachable : Strings.WirelessUsbFailed, ex,
                CommandLogText.Format(_log.GetEntries(device.Serial), 6));
        }
        finally
        {
            IsSwitching = false;
        }
    }

    public void Dispose() => _run?.Cancel();
}

public enum WirelessState
{
    Idle,
    Waiting,
    Pairing,
    Connecting,
    Done,
}
