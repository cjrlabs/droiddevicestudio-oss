using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Adb.PlatformTools;

/// <summary>Where adb.exe and fastboot.exe live once they are ready.</summary>
public sealed record PlatformToolsLocation(string Directory, string Version, bool IsOverride)
{
    public string AdbPath => Path.Combine(Directory, "adb.exe");

    public string FastbootPath => Path.Combine(Directory, "fastboot.exe");
}

public interface IPlatformToolsProvider
{
    /// <summary>The ready tools, or null when they still have to be downloaded.</summary>
    PlatformToolsLocation? Find();

    /// <summary>Downloads, verifies and unpacks the pinned release. Progress is 0..1.</summary>
    Task<PlatformToolsLocation> InstallAsync(IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>A pinned download (platform-tools, scrcpy) didn't match its size or SHA-256 (corrupt, truncated or tampered).</summary>
public sealed class PlatformToolsVerificationException(string message) : Exception(message);

/// <summary>
/// Keeps the pinned platform-tools under <c>&lt;data&gt;\platform-tools\&lt;version&gt;</c>.
/// A folder only counts once its marker file exists, which is written after verification and unpacking.
/// <para>Developers can point <c>DDS_PLATFORM_TOOLS</c> at an existing platform-tools folder.</para>
/// </summary>
public sealed partial class PlatformToolsProvider : IPlatformToolsProvider
{
    public const string OverrideVariable = "DDS_PLATFORM_TOOLS";
    private readonly PinnedToolInstaller _installer;
    private readonly PlatformToolsRelease _release;
    private readonly ILogger<PlatformToolsProvider> _logger;
    private readonly Func<string, string?> _environment;

    public PlatformToolsProvider(string dataDirectory, HttpClient http, ILogger<PlatformToolsProvider> logger)
        : this(dataDirectory, http, logger, PlatformToolsRelease.Pinned, Environment.GetEnvironmentVariable)
    {
    }

    internal PlatformToolsProvider(string dataDirectory, HttpClient http, ILogger<PlatformToolsProvider> logger, PlatformToolsRelease release, Func<string, string?> environment)
    {
        _installer = new PinnedToolInstaller(
            Path.Combine(dataDirectory, "platform-tools"),
            http,
            new PinnedZip(release.Version, release.Url, release.Size, release.Sha256, "platform-tools/", PlatformToolsRelease.RequiredFiles));
        _logger = logger;
        _release = release;
        _environment = environment;
    }

    public PlatformToolsLocation? Find()
    {
        if (_environment(OverrideVariable) is { Length: > 0 } custom)
        {
            return File.Exists(Path.Combine(custom, "adb.exe"))
                ? new PlatformToolsLocation(custom, "custom", IsOverride: true)
                : throw new DirectoryNotFoundException($"{OverrideVariable} points to '{custom}', which has no adb.exe.");
        }

        return _installer.IsInstalled
            ? new PlatformToolsLocation(_installer.VersionDirectory, _release.Version, IsOverride: false)
            : null;
    }

    public async Task<PlatformToolsLocation> InstallAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (Find() is { } ready)
        {
            return ready;
        }

        await _installer.InstallAsync(progress, cancellationToken).ConfigureAwait(false);
        LogInstalled(_logger, _release.Version);
        return Find()!;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "platform-tools {Version} downloaded and verified")]
    private static partial void LogInstalled(ILogger logger, string version);
}
