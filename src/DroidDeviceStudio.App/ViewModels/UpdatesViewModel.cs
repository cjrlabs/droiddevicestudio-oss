using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.App.Updates;
using Microsoft.Extensions.Logging;
using Velopack;

namespace DroidDeviceStudio.App.ViewModels;

public enum UpdateState
{
    /// <summary>Running from a build folder (dev, portable copy) or without a signing key.</summary>
    Unavailable,
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    ReadyToRestart,
    Failed,
}

/// <summary>
/// Updates from the GitHub releases of the public repo via Velopack. Checks once at start (quietly); the user
/// decides when to download and restart. Only signed feeds are accepted (see <see cref="SignedWebSource"/>).
/// One channel only: betas are published as GitHub pre-releases, which "latest" never points at.
/// </summary>
public sealed partial class UpdatesViewModel : ViewModelBase
{
    /// <summary>
    /// The newest non-pre-release GitHub release (a plain download, no API and no rate limit);
    /// DDS_UPDATE_FEED points a test install at a local server. Harmless to leave in release builds:
    /// a feed is only accepted with our signature. build/release.ps1 has the same URL.
    /// </summary>
    public static readonly Uri FeedUri = Environment.GetEnvironmentVariable("DDS_UPDATE_FEED") is { Length: > 0 } feed
        ? new Uri(feed.EndsWith('/') ? feed : feed + "/")
        : AppLinks.LatestReleaseDownload;

    private static readonly CompositeFormat s_availableFormat = CompositeFormat.Parse(Strings.UpdateAvailableFormat);
    private static readonly CompositeFormat s_downloadingFormat = CompositeFormat.Parse(Strings.UpdateDownloadingFormat);
    private static readonly HttpClient s_http = CreateHttpClient();

    /// <summary>The only channel; also used for installs from an old beta Setup.</summary>
    private const string Channel = "stable";

    private readonly ILogger<UpdatesViewModel> _logger;
    private UpdateManager? _manager;
    private UpdateInfo? _update;

    public UpdatesViewModel(ILogger<UpdatesViewModel> logger)
    {
        _logger = logger;
        CreateManager();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsAvailable), nameof(IsDownloading), nameof(IsReadyToRestart),
        nameof(CanCheck), nameof(IsUnavailable), nameof(HasUpdate))]
    public partial UpdateState State { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int Progress { get; private set; }

    [ObservableProperty]
    public partial UserError? Error { get; private set; }

    /// <summary>Version on offer, e.g. "0.2.0".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? AvailableVersion { get; private set; }

    public bool IsUnavailable => State == UpdateState.Unavailable;

    public bool IsAvailable => State == UpdateState.Available;

    public bool IsDownloading => State == UpdateState.Downloading;

    public bool IsReadyToRestart => State == UpdateState.ReadyToRestart;

    /// <summary>For the sidebar hint: something the user can act on.</summary>
    public bool HasUpdate => State is UpdateState.Available or UpdateState.ReadyToRestart;

    public bool CanCheck => State is UpdateState.Idle or UpdateState.UpToDate or UpdateState.Failed or UpdateState.Available;

    public string StatusText => State switch
    {
        UpdateState.Unavailable => Strings.UpdateUnavailable,
        UpdateState.Checking => Strings.UpdateChecking,
        UpdateState.UpToDate => Strings.UpdateUpToDate,
        UpdateState.Available => string.Format(CultureInfo.CurrentCulture, s_availableFormat, AvailableVersion),
        UpdateState.Downloading => string.Format(CultureInfo.CurrentCulture, s_downloadingFormat, AvailableVersion, Progress),
        UpdateState.ReadyToRestart => Strings.UpdateReady,
        UpdateState.Failed => Strings.UpdateFailedShort,
        _ => string.Empty,
    };

    /// <summary>Quiet check at start: failures only show on the settings page.</summary>
    public Task CheckOnStartAsync() => State == UpdateState.Unavailable ? Task.CompletedTask : CheckAsync();

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (_manager is null || State is UpdateState.Checking or UpdateState.Downloading)
        {
            return;
        }

        State = UpdateState.Checking;
        Error = null;
        try
        {
            _update = await _manager.CheckForUpdatesAsync().ConfigureAwait(true);
            AvailableVersion = _update?.TargetFullRelease.Version.ToString();
            State = _update is null ? UpdateState.UpToDate : UpdateState.Available;
            LogChecked(AvailableVersion);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(Strings.UpdateCheckFailed, ex);
        }
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (_manager is null || _update is null || State != UpdateState.Available)
        {
            return;
        }

        State = UpdateState.Downloading;
        Progress = 0;
        Error = null;
        try
        {
            await _manager.DownloadUpdatesAsync(_update, p => Avalonia.Threading.Dispatcher.UIThread.Post(() => Progress = p)).ConfigureAwait(true);
            State = UpdateState.ReadyToRestart;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(Strings.UpdateDownloadFailed, ex);
        }
    }

    [RelayCommand]
    private void Restart()
    {
        if (_manager is null || _update is null || State != UpdateState.ReadyToRestart)
        {
            return;
        }

        LogRestarting(AvailableVersion);
        _manager.ApplyUpdatesAndRestart(_update.TargetFullRelease);
    }

    private void CreateManager()
    {
        try
        {
            var options = new UpdateOptions { ExplicitChannel = Channel };
            var manager = new UpdateManager(new SignedWebSource(FeedUri, s_http), options);
            _manager = manager.IsInstalled && UpdateSignature.HasPublicKey ? manager : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException)
        {
            _logger.LogWarning(ex, "Update manager could not be created");
            _manager = null;
        }

        State = _manager is null ? UpdateState.Unavailable : UpdateState.Idle;
    }

    private void Fail(string message, Exception error)
    {
        _logger.LogWarning(error, "Update failed");
        Error = UserError.From(error is UpdateSignatureException ? Strings.UpdateSignatureFailed : message, error);
        State = UpdateState.Failed;
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DroidDeviceStudio/" + (typeof(UpdatesViewModel).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return http;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Update check: {Version}")]
    private partial void LogChecked(string? version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying update {Version} and restarting")]
    private partial void LogRestarting(string? version);
}
