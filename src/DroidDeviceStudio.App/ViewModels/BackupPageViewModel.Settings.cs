using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Settings;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Restoring settings: compared with the device first, then only the ticked ones are set. Wi-Fi networks are only
/// listed (Android never hands out their passwords).
/// </summary>
public sealed partial class BackupPageViewModel
{
    public ObservableCollection<SettingRowViewModel> SettingRows { get; } = [];

    public ObservableCollection<string> SettingsResultLines { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCompareSettings))]
    public partial bool IsLoadingSettings { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCompareSettings), nameof(CanApplySettings))]
    public partial bool IsComparingSettings { get; private set; }

    [ObservableProperty]
    public partial string? SettingsCompareText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWifi))]
    public partial string? WifiText { get; private set; }

    public bool HasWifi => WifiText is not null;

    public bool CanCompareSettings => HasDevice && !IsRunning && !IsLoadingSettings && !IsComparingSettings
        && SelectedSnapshot is { HasSettings: true } snapshot && (!snapshot.Snapshot.Encrypted || !string.IsNullOrEmpty(RestorePassword));

    public bool CanApplySettings => IsComparingSettings && !IsRunning && SettingRows.Any(r => r.IsChecked);

    partial void OnRestorePasswordChanged(string? value) => OnPropertyChanged(nameof(CanCompareSettings));

    [RelayCommand]
    private async Task CompareSettingsAsync()
    {
        if (Device is not { } device || SelectedBackup is not { } backup || SelectedSnapshot is not { } snapshot || !CanCompareSettings)
        {
            return;
        }

        IsLoadingSettings = true;
        Error = null;
        SettingsResultLines.Clear();
        try
        {
            var saved = await _backup.ReadSettingsAsync(backup.Folder, snapshot.Snapshot, RestorePassword, CancellationToken.None).ConfigureAwait(true);
            var current = await _deviceSettings.ReadAsync(device.Serial, CancellationToken.None).ConfigureAwait(true);
            ShowComparison(saved ?? new DeviceSettingsData(), current);
        }
        catch (VaultPasswordException)
        {
            Error = new UserError(Strings.RestoreWrongPassword, Strings.RestoreWrongPasswordHint, null);
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.RestoreSettingsFailed, ex, CommandsText);
        }
        finally
        {
            IsLoadingSettings = false;
        }
    }

    private void ShowComparison(DeviceSettingsData saved, DeviceSettingsData current)
    {
        SettingRows.Clear();
        var now = current.Settings.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var same = 0;
        foreach (var setting in saved.Settings)
        {
            if (SettingsCatalog.Find(setting.Id) is not { } definition || !now.TryGetValue(setting.Id, out var there))
            {
                continue; // not on this device (e.g. a second SIM's ringtone)
            }

            if (SettingTexts.IsSame(definition, setting, there))
            {
                same++;
                continue;
            }

            var row = new SettingRowViewModel(setting, SettingTexts.Label(definition),
                string.Format(CultureInfo.CurrentCulture, Formats.RestoreSettingsChange, SettingTexts.Value(definition, there), SettingTexts.Value(definition, setting)));
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanApplySettings));
            SettingRows.Add(row);
        }

        SettingsCompareText = SettingRows.Count == 0
            ? Strings.RestoreSettingsAllSame
            : string.Format(CultureInfo.CurrentCulture, Formats.RestoreSettingsDifferent, SettingRows.Count, same);
        WifiText = saved.Wifi.Count == 0
            ? null
            : string.Format(CultureInfo.CurrentCulture, Formats.RestoreSettingsWifi, saved.Wifi.Count, string.Join(", ", saved.Wifi.Select(w => w.Ssid)));
        IsComparingSettings = true;
        OnPropertyChanged(nameof(CanApplySettings));
    }

    [RelayCommand]
    private void CloseSettingsCompare()
    {
        IsComparingSettings = false;
        SettingRows.Clear();
        SettingsCompareText = null;
        WifiText = null;
    }

    [RelayCommand]
    private async Task ApplySettingsAsync()
    {
        if (Device is not { } device || !CanApplySettings)
        {
            return;
        }

        var chosen = SettingRows.Where(r => r.IsChecked).Select(r => r.Setting).ToList();
        IsLoadingSettings = true;
        Error = null;
        try
        {
            var result = await _deviceSettings.ApplyAsync(device.Serial, chosen, CancellationToken.None).ConfigureAwait(true);
            CloseSettingsCompare();
            SettingsResultLines.Clear();
            SettingsResultLines.Add(string.Format(CultureInfo.CurrentCulture, Formats.RestoreSettingsApplied, result.Applied));
            foreach (var (id, reason) in result.Skipped)
            {
                var label = SettingsCatalog.Find(id) is { } definition ? SettingTexts.Label(definition) : id;
                var title = chosen.FirstOrDefault(s => s.Id == id)?.Value ?? "";
                SettingsResultLines.Add(reason == SettingSkip.ToneMissing
                    ? string.Format(CultureInfo.CurrentCulture, Formats.RestoreSettingsToneMissing, label, title)
                    : string.Format(CultureInfo.CurrentCulture, Formats.RestoreSettingsNotOnDevice, label));
            }
        }
#pragma warning disable CA1031 // Shown on the page.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = UserError.From(Strings.RestoreSettingsFailed, ex, CommandsText);
        }
        finally
        {
            IsLoadingSettings = false;
        }
    }
}

/// <summary>One setting that differs: ticked by default.</summary>
public sealed partial class SettingRowViewModel(SavedSetting setting, string label, string changeText) : ObservableObject
{
    public SavedSetting Setting { get; } = setting;

    public string Label { get; } = label;

    /// <summary>"Now: 5 min → From the backup: 10 min".</summary>
    public string ChangeText { get; } = changeText;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = true;
}

/// <summary>Names and readable values for the settings of <see cref="SettingsCatalog"/>.</summary>
internal static class SettingTexts
{
    public static string Label(SettingDefinition definition) => definition.Id switch
    {
        "ringtone" => Strings.SettingRingtone,
        "ringtone2" => Strings.SettingRingtone2,
        "notification" => Strings.SettingNotification,
        "alarm" => Strings.SettingAlarm,
        "volumeRing" => Strings.SettingVolumeRing,
        "volumeMedia" => Strings.SettingVolumeMedia,
        "volumeAlarm" => Strings.SettingVolumeAlarm,
        "volumeNotification" => Strings.SettingVolumeNotification,
        "vibrateWhenRinging" => Strings.SettingVibrateWhenRinging,
        "haptic" => Strings.SettingHaptic,
        "touchSounds" => Strings.SettingTouchSounds,
        "dialpadTones" => Strings.SettingDialpadTones,
        "lockSounds" => Strings.SettingLockSounds,
        "screenTimeout" => Strings.SettingScreenTimeout,
        "autoBrightness" => Strings.SettingAutoBrightness,
        "autoRotate" => Strings.SettingAutoRotate,
        "fontScale" => Strings.SettingFontScale,
        "timeFormat" => Strings.SettingTimeFormat,
        "autoTime" => Strings.SettingAutoTime,
        "autoTimeZone" => Strings.SettingAutoTimeZone,
        _ => definition.Id,
    };

    public static string Value(SettingDefinition definition, SavedSetting setting)
    {
        switch (definition.Kind)
        {
            case SettingKind.Tone:
                return setting.Value;
            case SettingKind.Volume:
                return string.Format(CultureInfo.CurrentCulture, Formats.SettingVolumeValue, setting.Value, setting.Max ?? 0);
        }

        var v = setting.Value;
        switch (definition.Id)
        {
            case "screenTimeout" when long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms):
                return ms < 60_000
                    ? string.Format(CultureInfo.CurrentCulture, Formats.SettingSeconds, ms / 1000)
                    : string.Format(CultureInfo.CurrentCulture, Formats.SettingMinutes, ms / 60_000);
            case "fontScale" when double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale):
                return string.Format(CultureInfo.CurrentCulture, "{0:0} %", scale * 100);
            case "timeFormat":
                return v == "12" ? Strings.SettingTime12 : Strings.SettingTime24;
            default:
                return v switch
                {
                    "1" => Strings.SettingOn,
                    "0" => Strings.SettingOff,
                    _ => v,
                };
        }
    }

    /// <summary>Same as on the device: volumes compared in the device's range, everything else as saved.</summary>
    public static bool IsSame(SettingDefinition definition, SavedSetting saved, SavedSetting current)
    {
        if (definition.Kind == SettingKind.Volume
            && int.TryParse(saved.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
            && int.TryParse(current.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var now))
        {
            var max = current.Max ?? 0;
            return SettingsParsers.ScaleVolume(level, saved.Max ?? max, 0, max) == now;
        }

        return string.Equals(saved.Value, current.Value, StringComparison.Ordinal);
    }
}
