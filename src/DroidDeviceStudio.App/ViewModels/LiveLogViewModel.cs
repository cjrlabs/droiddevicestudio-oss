using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Diagnostics;
using DroidDeviceStudio.Device;

namespace DroidDeviceStudio.App.ViewModels;

public enum LogFilterLevel
{
    All,
    Warnings,
    Errors,
}

/// <summary>
/// Live logcat of one device. Lines arrive on a background thread into a queue and reach the UI in
/// batches (4× per second), so a chatty device never floods the dispatcher.
/// </summary>
public sealed partial class LiveLogViewModel : ViewModelBase, IDisposable
{
    /// <summary>Kept in memory; older lines drop out (export saves what is kept).</summary>
    internal const int MaxLines = 20_000;

    private const int HistoryLines = 500;

    private readonly IDiagnosticsService _diagnostics;
    private readonly ConcurrentQueue<LogEntry> _incoming = new();
    private readonly List<LogEntry> _all = [];
    private readonly DispatcherTimer _flush;
    private CancellationTokenSource? _stream;

    public LiveLogViewModel(IDiagnosticsService diagnostics)
    {
        _diagnostics = diagnostics;
        _flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _flush.Tick += (_, _) => Flush();
        SelectedLevel = Levels[0];
    }

    public ObservableCollection<LogEntry> Visible { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    public partial bool IsRunning { get; private set; }

    public bool IsStopped => !IsRunning;

    /// <summary>While paused, lines are still collected but the view doesn't move.</summary>
    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    [ObservableProperty]
    public partial string? SearchText { get; set; }

    [ObservableProperty]
    public partial LogFilterLevel Level { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public string LineCountText => string.Format(CultureInfo.CurrentCulture, Formats.LogLineCount, Visible.Count, _all.Count);

    public IReadOnlyList<SettingChoice> Levels { get; } =
    [
        new(nameof(LogFilterLevel.All), Strings.LogLevelAll),
        new(nameof(LogFilterLevel.Warnings), Strings.LogLevelWarnings),
        new(nameof(LogFilterLevel.Errors), Strings.LogLevelErrors),
    ];

    [ObservableProperty]
    public partial SettingChoice? SelectedLevel { get; set; }

    partial void OnSelectedLevelChanged(SettingChoice? value)
        => Level = Enum.TryParse<LogFilterLevel>(value?.Key, out var level) ? level : LogFilterLevel.All;

    /// <summary>The device the log belongs to; null when none is ready.</summary>
    public string? Serial { get; private set; }

    /// <summary>Raised after a batch was added (the view scrolls to the end unless paused).</summary>
    public event EventHandler? LinesAdded;

    internal void SetDevice(string? serial)
    {
        if (serial == Serial)
        {
            return;
        }

        Stop();
        Serial = serial;
        _ready = serial is not null;
        _all.Clear();
        Visible.Clear();
        Error = null;
        OnPropertyChanged(nameof(LineCountText));
        StartCommand.NotifyCanExecuteChanged();
    }

    // IsRunning is what the user chose (Start/Stop). The stream itself only runs while the log is on screen and the
    // device is ready; in between it pauses and continues from the last line, so nothing is lost or doubled.
    private bool _active;
    private bool _ready;

    /// <summary>The log tab is on screen (page shown and tab selected). Off screen the stream rests.</summary>
    internal void SetActive(bool active)
    {
        _active = active;
        if (active)
        {
            TryResume();
        }
        else
        {
            Halt();
        }
    }

    /// <summary>The device is ready (again), e.g. after a restart: continue where the log stopped.</summary>
    internal void SetReady(bool ready)
    {
        _ready = ready;
        if (ready)
        {
            TryResume();
        }
        else
        {
            Halt();
        }
    }

    private bool CanStart() => Serial is not null && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (Serial is null)
        {
            return;
        }

        Error = null;
        IsRunning = true;
        StartCommand.NotifyCanExecuteChanged();
        _flush.Start();
        TryResume();
    }

    [RelayCommand]
    private void Stop()
    {
        Halt();
        _flush.Stop();
        IsRunning = false;
        StartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ends the stream but keeps the user's choice; <see cref="TryResume"/> continues it.</summary>
    private void Halt()
    {
        _stream?.Cancel();
        _stream?.Dispose();
        _stream = null;
        Flush();
    }

    private void TryResume()
    {
        if (!IsRunning || !_active || !_ready || _stream is not null || Serial is not { } serial)
        {
            return;
        }

        if (Error?.Message == Strings.LogWaitingForDevice)
        {
            Error = null;
        }

        _stream = new CancellationTokenSource();
        _flush.Start();

        // Continue from the last line we have (the same lines at that millisecond are skipped); else the recent history.
        var last = _all.LastOrDefault(e => e.Time is not null)?.Time;
        _ = PumpAsync(serial, last, _stream.Token);
    }

    [RelayCommand]
    private void Clear()
    {
        _all.Clear();
        Visible.Clear();
        OnPropertyChanged(nameof(LineCountText));
    }

    /// <summary>All kept lines as logcat printed them (for export).</summary>
    internal IEnumerable<string> RawLines() => _all.Select(e => e.Raw);

    private async Task PumpAsync(string serial, DateTime? since, CancellationToken token)
    {
        // Lines we already have at the resume millisecond: logcat -T repeats them.
        var known = since is null
            ? []
            : _all.Where(e => e.Time == since).Select(e => e.Raw).ToHashSet(StringComparer.Ordinal);
        var ended = false;
        Exception? failure = null;
        try
        {
            await Task.Run(
                async () =>
                {
                    await foreach (var entry in _diagnostics.StreamLogAsync(serial, HistoryLines, token, since).ConfigureAwait(false))
                    {
                        // On resume, skip what we have and logcat's "--------- beginning of" dividers.
                        if (since is not null && (entry.Time is null || (entry.Time == since && known.Contains(entry.Raw))))
                        {
                            continue;
                        }

                        _incoming.Enqueue(entry);
                    }
                },
                token).ConfigureAwait(true);
            ended = !token.IsCancellationRequested;
            if (ended)
            {
                // Device unplugged or restarting: say so, and continue by itself once it is ready again.
                Error = UserError.Plain(Strings.LogWaitingForDevice);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Shown above the log.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            ended = true;
            failure = ex;
        }
        finally
        {
            if (_stream?.Token == token)
            {
                Halt();
            }
        }

        // An unplugged cable breaks the stream a moment before adb reports the device gone. Wait that moment out:
        // gone or restarting is the usual "waiting for the device", only a device that is still there failed.
        if (failure is not null)
        {
            await Task.Delay(BreakGrace, CancellationToken.None).ConfigureAwait(true);
            Error = Serial != serial || !_ready
                ? UserError.Plain(Strings.LogWaitingForDevice)
                : UserError.From(Strings.LogStreamFailed, failure);
            return;
        }

        // The device may still count as ready for a moment (or logcat just quit): try again a little later. A restart
        // shows up as "not ready" in between, and SetReady(true) resumes then.
        if (ended)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None).ConfigureAwait(true);
            if (Serial == serial && Error is not null && Error.Message == Strings.LogWaitingForDevice)
            {
                TryResumeAfterBreak();
            }
        }
    }

    /// <summary>How long adb may take to report an unplugged device after its stream broke.</summary>
    private static readonly TimeSpan BreakGrace = TimeSpan.FromSeconds(3);

    private void TryResumeAfterBreak()
    {
        if (IsRunning && _active && _ready && _stream is null)
        {
            Error = null;
            TryResume();
        }
    }

    private void Flush()
    {
        if (_incoming.IsEmpty)
        {
            return;
        }

        var added = false;
        while (_incoming.TryDequeue(out var entry))
        {
            _all.Add(entry);
            if (Matches(entry))
            {
                Visible.Add(entry);
                added = true;
            }
        }

        Trim();
        OnPropertyChanged(nameof(LineCountText));
        if (added && !IsPaused)
        {
            LinesAdded?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Trim()
    {
        var excess = _all.Count - MaxLines;
        if (excess <= 0)
        {
            return;
        }

        var dropped = _all.GetRange(0, excess);
        _all.RemoveRange(0, excess);
        foreach (var entry in dropped)
        {
            if (Visible.Count > 0 && ReferenceEquals(Visible[0], entry))
            {
                Visible.RemoveAt(0);
            }
        }
    }

    private bool Matches(LogEntry entry)
    {
        var levelOk = Level switch
        {
            LogFilterLevel.Warnings => entry.Level >= LogLevel.Warning,
            LogFilterLevel.Errors => entry.Level >= LogLevel.Error,
            _ => true,
        };
        return levelOk && (string.IsNullOrWhiteSpace(SearchText)
            || entry.Raw.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private void Refilter()
    {
        Visible.Clear();
        foreach (var entry in _all.Where(Matches))
        {
            Visible.Add(entry);
        }

        OnPropertyChanged(nameof(LineCountText));
        LinesAdded?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSearchTextChanged(string? value) => Refilter();

    partial void OnLevelChanged(LogFilterLevel value) => Refilter();

    public void Dispose()
    {
        Stop();
        _flush.Stop();
    }
}
