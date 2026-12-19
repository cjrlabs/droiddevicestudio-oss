using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Mirroring;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// Screen mirroring: scrcpy's window, optionally with a recording in Videos\DroidDevice Studio. The first start
/// downloads scrcpy (pinned, verified).
/// </summary>
public sealed record MirrorDisplayChoice(int Id, string Label);

public sealed partial class DeviceItemViewModel
{
    private CancellationTokenSource? _mirrorRun;
    private string? _recordingPath;

    public bool ShowMirrorAction => IsOk && Feature(Features.ScreenMirror).IsEnabled;

    /// <summary>Sound is forwarded from Android 11 on; older devices mirror silently.</summary>
    public bool CanMirrorAudio => Snapshot.Sdk is null or >= ScrcpyArguments.AudioMinSdk;

    public bool ShowMirrorAudioNote => !CanMirrorAudio;

    [ObservableProperty]
    public partial bool MirrorAudio { get; set; } = true;

    [ObservableProperty]
    public partial bool MirrorScreenOff { get; set; }

    [ObservableProperty]
    public partial bool MirrorRecord { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMirrorIdle), nameof(CanStartMirror))]
    public partial bool IsMirroring { get; private set; }

    public bool IsMirrorIdle => !IsMirroring;

    public bool CanStartMirror => ShowMirrorAction && !IsMirroring;

    /// <summary>Download progress 0..100 while scrcpy is fetched on first use.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadingMirror))]
    public partial double? MirrorDownloadPercent { get; private set; }

    public bool IsDownloadingMirror => MirrorDownloadPercent is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMirrorMessage))]
    public partial string? MirrorMessage { get; private set; }

    public bool HasMirrorMessage => MirrorMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMirrorError))]
    public partial UserError? MirrorError { get; private set; }

    public bool HasMirrorError => MirrorError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecording))]
    public partial string? RecordingMessage { get; private set; }

    public bool HasRecording => RecordingMessage is not null;

    public IReadOnlyList<SettingChoice> MirrorQualities { get; } =
    [
        new(nameof(MirrorQuality.Original), Strings.MirrorQualityOriginal),
        new(nameof(MirrorQuality.FullHd), Strings.MirrorQualityFullHd),
        new(nameof(MirrorQuality.Saver), Strings.MirrorQualitySaver),
    ];

    /// <summary>One choice for all devices (it is about the PC and the cable more than the phone).</summary>
    public SettingChoice? SelectedMirrorQuality
    {
        get => MirrorQualities.FirstOrDefault(q => q.Key == _settings.MirrorQuality.ToString()) ?? MirrorQualities[0];
        set
        {
            if (value is not null && Enum.TryParse<MirrorQuality>(value.Key, out var quality) && quality != _settings.MirrorQuality)
            {
                _settings.MirrorQuality = quality;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The window opens where it was last time (per device and screen).</summary>
    public bool HasSavedMirrorWindow => _settings.GetMirrorWindow(MirrorWindowKey) is not null;

    [RelayCommand]
    private void ResetMirrorWindow()
    {
        _settings.SetMirrorWindow(MirrorWindowKey, null);
        OnPropertyChanged(nameof(HasSavedMirrorWindow));
    }

    // A second screen has its own size and shape, so its window has its own place.
    private string MirrorWindowKey => SelectedMirrorDisplay is { Id: > 0 } display
        ? Serial + "#display" + display.Id.ToString(CultureInfo.InvariantCulture)
        : Serial;

    // ---- Screens (AYN Thor, the Flip's cover screen when it is on) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeveralMirrorDisplays))]
    public partial IReadOnlyList<MirrorDisplayChoice> MirrorDisplays { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedMirrorWindow))]
    public partial MirrorDisplayChoice? SelectedMirrorDisplay { get; set; }

    /// <summary>The choice only shows when the device has more than one screen on.</summary>
    public bool HasSeveralMirrorDisplays => MirrorDisplays.Count > 1;

    [ObservableProperty]
    public partial bool IsLoadingMirrorDisplays { get; private set; }

    [RelayCommand]
    private Task RefreshMirrorDisplaysAsync() => LoadMirrorDisplaysAsync();

    /// <summary>Asks scrcpy which screens are on (once scrcpy is downloaded; it takes about a second).</summary>
    private async Task LoadMirrorDisplaysAsync()
    {
        if (!ShowMirrorAction || IsMirroring || IsLoadingMirrorDisplays || !_mirror.IsReady || !TryGetLifetime(out var token))
        {
            return;
        }

        IsLoadingMirrorDisplays = true;
        try
        {
            var displays = await _mirror.ListDisplaysAsync(Serial, token).ConfigureAwait(true);
            var choices = displays.Select((d, i) => new MirrorDisplayChoice(d.Id, DisplayLabel(d, i))).ToList();
            var keep = SelectedMirrorDisplay?.Id;
            MirrorDisplays = choices;
            SelectedMirrorDisplay = choices.FirstOrDefault(c => c.Id == keep) ?? (choices.Count > 0 ? choices[0] : null);
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Without the list the main screen is mirrored, as before.
        catch (Exception)
#pragma warning restore CA1031
        {
            MirrorDisplays = [];
            SelectedMirrorDisplay = null;
        }
        finally
        {
            IsLoadingMirrorDisplays = false;
        }
    }

    private static string DisplayLabel(MirrorDisplay display, int index)
    {
        var name = display.Id == 0 ? Strings.MirrorDisplayMain : string.Format(CultureInfo.CurrentCulture, Formats.MirrorDisplayNumber, index + 1);
        return display.Width > 0 ? string.Format(CultureInfo.CurrentCulture, Formats.MirrorDisplaySize, name, display.Width, display.Height) : name;
    }

    /// <summary>Videos\DroidDevice Studio, next to where screenshots go in Pictures.</summary>
    internal static string RecordingFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "DroidDevice Studio");

    [RelayCommand]
    private async Task StartMirrorAsync()
    {
        if (!CanStartMirror || !TryGetLifetime(out var lifetime))
        {
            return;
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _mirrorRun = run;
        IsMirroring = true;
        MirrorError = null;
        RecordingMessage = null;
        var record = MirrorRecord ? UniquePath(RecordingFolder, CaptureFileName(Title, DateTime.Now, ".mp4")) : null;
        try
        {
            if (!_mirror.IsReady)
            {
                MirrorDownloadPercent = 0;
                MirrorMessage = Strings.MirrorDownloading;
                var progress = new Progress<double>(p => MirrorDownloadPercent = Math.Round(p * 100));
                try
                {
                    await _mirror.PrepareAsync(progress, run.Token).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MirrorError = UserError.From(Strings.MirrorDownloadFailed, ex);
                    return;
                }
                finally
                {
                    MirrorDownloadPercent = null;
                }
            }

            MirrorMessage = record is null ? Strings.MirrorRunning : Strings.MirrorRunningRecording;
            var windowKey = MirrorWindowKey;
            var options = new MirrorOptions(Title, MirrorAudio && CanMirrorAudio, MirrorScreenOff, record, _settings.MirrorQuality,
                _settings.GetMirrorWindow(windowKey), SelectedMirrorDisplay?.Id);
            var result = await _mirror.RunAsync(Serial, options, run.Token).ConfigureAwait(true);
            if (result.Window is { } window)
            {
                _settings.SetMirrorWindow(windowKey, window);
                OnPropertyChanged(nameof(HasSavedMirrorWindow));
            }

            if (result.End == MirrorEnd.Disconnected)
            {
                MirrorError = UserError.Plain(Strings.MirrorDisconnected);
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown to the user with the technical details.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            MirrorError = UserError.From(Strings.MirrorFailed, ex, CommandsText) with { Hint = Strings.MirrorFailedHint };
        }
        finally
        {
            _mirrorRun = null;
            IsMirroring = false;
            MirrorMessage = null;
            if (record is not null && File.Exists(record) && new FileInfo(record).Length > 0)
            {
                _recordingPath = record;
                RecordingMessage = string.Format(CultureInfo.CurrentCulture, Formats.MirrorRecordingSaved, Path.GetFileName(record));
            }

            OnPropertyChanged(nameof(CommandsText));
        }

        // A screen may have been switched on or off meanwhile (Flip folded, Thor's lower screen).
        _ = LoadMirrorDisplaysAsync();
    }

    /// <summary>Closes the window the friendly way, so the recording is complete.</summary>
    [RelayCommand]
    private void StopMirror() => _mirrorRun?.Cancel();

    [RelayCommand]
    private void OpenRecording()
    {
        if (_recordingPath is { } path && File.Exists(path))
        {
            UrlLauncher.Open(path);
        }
    }

    [RelayCommand]
    private void ShowRecordingInFolder()
    {
        if (_recordingPath is { } path && File.Exists(path))
        {
            UrlLauncher.ShowInFolder(path);
        }
    }

    [RelayCommand]
    private void CloseRecording() => RecordingMessage = null;
}
