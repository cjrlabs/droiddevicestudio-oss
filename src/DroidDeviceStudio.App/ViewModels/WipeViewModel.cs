using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// "Erase device", over the pages. Explains what gets lost, warns about the account lock after the reset (FRP),
/// and only erases after the user typed the device name. Where Android refuses (plain device admins on Android 14+),
/// it opens the reset screen on the phone instead.
/// </summary>
public sealed partial class WipeViewModel(IDeviceWipeService service, ICommandLog log) : ObservableObject
{
    private DeviceItemViewModel? _device;
    private Action? _openBackup;
    private bool _companion;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    public string DeviceTitle => _device?.Title ?? "";

    public string ConsequencesText => string.Format(CultureInfo.CurrentCulture, Formats.WipeConsequences, DeviceTitle);

    public string ConfirmLabel => string.Format(CultureInfo.CurrentCulture, Formats.WipeConfirmLabel, DeviceTitle);

    internal void Open(DeviceItemViewModel device, Action openBackup)
    {
        _device = device;
        _openBackup = openBackup;
        _companion = device.Feature(Features.DeviceWipe).IsEnabled;
        ConfirmText = null;
        Check = null;
        Error = null;
        State = WipeState.Checking;
        SettingsOpened = null;
        OnPropertyChanged(nameof(DeviceTitle));
        OnPropertyChanged(nameof(ConsequencesText));
        OnPropertyChanged(nameof(ConfirmLabel));
        IsOpen = true;
        _ = CheckAsync(device.Serial);
    }

    [RelayCommand]
    private void Close()
    {
        // A running erase can't be called back; the window may close, the phone goes on.
        IsOpen = false;
    }

    [RelayCommand]
    private void OpenBackup()
    {
        IsOpen = false;
        _openBackup?.Invoke();
    }

    // ---- Before erasing ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking), nameof(IsReady), nameof(IsWiping), nameof(IsStarted), nameof(IsRefused), nameof(CanEnterConfirmation))]
    [NotifyCanExecuteChangedFor(nameof(WipeCommand))]
    public partial WipeState State { get; private set; }

    public bool IsChecking => State == WipeState.Checking;

    public bool IsReady => State == WipeState.Ready;

    public bool IsWiping => State == WipeState.Wiping;

    public bool IsStarted => State == WipeState.Started;

    public bool IsRefused => State == WipeState.Refused;

    public bool CanEnterConfirmation => State == WipeState.Ready;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccountLock), nameof(HasNoAccountLock), nameof(AccountText))]
    public partial WipeCheck? Check { get; private set; }

    public bool HasAccountLock => Check?.HasAccountLock == true;

    public bool HasNoAccountLock => Check is { GoogleAccounts: 0, SamsungAccount: not true };

    public string? AccountText => Check switch
    {
        { GoogleAccounts: > 0, SamsungAccount: true } => Strings.WipeAccountGoogle + " " + Strings.WipeAccountSamsung,
        { GoogleAccounts: > 0 } => Strings.WipeAccountGoogle,
        { SamsungAccount: true } => Strings.WipeAccountSamsung,
        _ => null,
    };

    private async Task CheckAsync(string serial)
    {
        try
        {
            Check = await service.CheckAsync(serial, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Without the check the warning stays general; erasing still works.
        catch (Exception)
#pragma warning restore CA1031
        {
            Check = new WipeCheck(null, null);
        }

        if (State == WipeState.Checking && _device?.Serial == serial)
        {
            State = WipeState.Ready;
        }
    }

    // ---- Confirmation and erasing ----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(WipeCommand))]
    public partial string? ConfirmText { get; set; }

    /// <summary>The device name, typed: a click alone is too easy for something that can't be undone.</summary>
    private bool CanWipe() => State == WipeState.Ready && _device is { IsOk: true }
        && string.Equals(ConfirmText?.Trim(), DeviceTitle.Trim(), StringComparison.OrdinalIgnoreCase);

    [RelayCommand(CanExecute = nameof(CanWipe))]
    private async Task WipeAsync()
    {
        if (_device is not { } device)
        {
            return;
        }

        if (!_companion)
        {
            // This build has no companion: only the phone's own reset screen is left.
            State = WipeState.Refused;
            return;
        }

        State = WipeState.Wiping;
        Error = null;
        try
        {
            var outcome = await service.WipeAsync(device.Serial, CancellationToken.None).ConfigureAwait(true);
            switch (outcome)
            {
                case WipeOutcome.Started:
                    State = WipeState.Started;
                    break;
                case WipeOutcome.NotAllowed:
                    State = WipeState.Refused;
                    break;
                default:
                    State = WipeState.Ready;
                    Error = UserError.Plain(Strings.WipeFailed);
                    break;
            }
        }
#pragma warning disable CA1031 // Shown in the window.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            State = WipeState.Ready;
            Error = UserError.From(Strings.WipeFailed, ex, CommandLogText.Format(log.GetEntries(device.Serial), 8));
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    // ---- On the phone instead ----

    /// <summary>Null: not tried yet; otherwise the page that is open on the phone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SettingsHint), nameof(HasSettingsHint))]
    public partial ResetScreen? SettingsOpened { get; private set; }

    public string? SettingsHint => SettingsOpened switch
    {
        ResetScreen.ResetList => Strings.WipeSettingsResetList,
        ResetScreen.System => Strings.WipeSettingsSystem,
        ResetScreen.Settings => Strings.WipeSettingsFallback,
        _ => null,
    };

    public bool HasSettingsHint => SettingsHint is not null;

    [RelayCommand]
    private async Task OpenResetSettingsAsync()
    {
        if (_device is not { IsOk: true } device)
        {
            return;
        }

        try
        {
            SettingsOpened = await service.OpenResetSettingsAsync(device.Serial, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Shown in the window.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.WipeSettingsFailed, ex, CommandLogText.Format(log.GetEntries(device.Serial), 8));
        }
    }
}

public enum WipeState
{
    Checking,
    Ready,
    Wiping,
    Started,
    Refused,
}
