using DroidDeviceStudio.Adb.PlatformTools;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Adb.Scrcpy;

/// <summary>
/// One scrcpy release for Windows from GitHub (Genymobile/scrcpy, Apache-2.0). Downloaded on first use, like
/// platform-tools, so we never ship its FFmpeg/SDL/libusb DLLs ourselves.
/// </summary>
public sealed record ScrcpyRelease(string Version, Uri Url, long Size, string Sha256)
{
    /// <summary>
    /// Update deliberately after a device test: new Version + Url, then size and SHA-256 of the zip (GitHub shows the
    /// digest on the release page). 5.0.1: FFmpeg is the LGPL build (checked in avcodec's license string).
    /// </summary>
    public static ScrcpyRelease Pinned { get; } = new(
        "5.0.1",
        new Uri("https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/scrcpy-win64-v5.0.1.zip"),
        11_264_634,
        "b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5");

    /// <summary>
    /// What scrcpy needs to run. Not its adb.exe and adb DLLs: it uses ours (environment variable ADB), so there is
    /// only one adb version talking to the server.
    /// </summary>
    public static IReadOnlyList<string> RequiredFiles { get; } =
    [
        "scrcpy.exe", "scrcpy-server", "SDL3.dll", "avcodec-63.dll", "avformat-63.dll", "avutil-61.dll",
        "swresample-7.dll", "libusb-1.0.dll", "scrcpy.png", "disconnected.png", "LICENSE.txt",
    ];

    internal string EntryPrefix => $"scrcpy-win64-v{Version}/";
}

/// <summary>Where scrcpy.exe lives once it is ready.</summary>
public sealed record ScrcpyLocation(string Directory, string Version)
{
    public string ExePath => Path.Combine(Directory, "scrcpy.exe");
}

public interface IScrcpyProvider
{
    /// <summary>The ready scrcpy, or null when it still has to be downloaded.</summary>
    ScrcpyLocation? Find();

    /// <summary>Downloads, verifies and unpacks the pinned release (about 11 MB). Progress is 0..1.</summary>
    /// <exception cref="PlatformToolsVerificationException">The download was corrupt or tampered with.</exception>
    Task<ScrcpyLocation> InstallAsync(IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Keeps the pinned scrcpy under <c>&lt;data&gt;\scrcpy\&lt;version&gt;</c>.
/// Developers can point <c>DDS_SCRCPY</c> at an existing scrcpy folder.
/// </summary>
public sealed partial class ScrcpyProvider : IScrcpyProvider
{
    public const string OverrideVariable = "DDS_SCRCPY";

    private readonly PinnedToolInstaller _installer;
    private readonly ScrcpyRelease _release;
    private readonly ILogger<ScrcpyProvider> _logger;
    private readonly Func<string, string?> _environment;

    public ScrcpyProvider(string dataDirectory, HttpClient http, ILogger<ScrcpyProvider> logger)
        : this(dataDirectory, http, logger, ScrcpyRelease.Pinned, Environment.GetEnvironmentVariable)
    {
    }

    internal ScrcpyProvider(string dataDirectory, HttpClient http, ILogger<ScrcpyProvider> logger, ScrcpyRelease release, Func<string, string?> environment)
    {
        _release = release;
        _logger = logger;
        _environment = environment;
        _installer = new PinnedToolInstaller(
            Path.Combine(dataDirectory, "scrcpy"),
            http,
            new PinnedZip(release.Version, release.Url, release.Size, release.Sha256, release.EntryPrefix, ScrcpyRelease.RequiredFiles));
    }

    public ScrcpyLocation? Find()
    {
        if (_environment(OverrideVariable) is { Length: > 0 } custom)
        {
            return File.Exists(Path.Combine(custom, "scrcpy.exe"))
                ? new ScrcpyLocation(custom, "custom")
                : throw new DirectoryNotFoundException($"{OverrideVariable} points to '{custom}', which has no scrcpy.exe.");
        }

        return _installer.IsInstalled ? new ScrcpyLocation(_installer.VersionDirectory, _release.Version) : null;
    }

    public async Task<ScrcpyLocation> InstallAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (Find() is { } ready)
        {
            return ready;
        }

        await _installer.InstallAsync(progress, cancellationToken).ConfigureAwait(false);
        LogInstalled(_logger, _release.Version);
        return Find()!;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "scrcpy {Version} downloaded and verified")]
    private static partial void LogInstalled(ILogger logger, string version);
}
