namespace DroidDeviceStudio.Core.Apps;

/// <summary>PackageManager's COMPONENT_ENABLED_STATE_* for one user (the <c>enabled=</c> value in dumpsys).</summary>
public enum AppEnabledState
{
    /// <summary>As declared in the manifest (normally enabled).</summary>
    Default = 0,
    Enabled = 1,

    /// <summary>Disabled by the system or a device policy.</summary>
    Disabled = 2,

    /// <summary>Disabled by the user (Settings → "Disable", or <c>pm disable-user</c>).</summary>
    DisabledUser = 3,

    /// <summary>
    /// Asleep: re-enabled as soon as the user opens it. Samsung's "auto_disabler" sets this on rarely used apps,
    /// so it must not look like "disabled" in the UI.
    /// </summary>
    DisabledUntilUsed = 4,
}

/// <summary>One installed package for one Android user, from <c>dumpsys package packages</c>.</summary>
public sealed record AppPackage
{
    public required string PackageName { get; init; }

    public string? VersionName { get; init; }

    public long? VersionCode { get; init; }

    public int? MinSdk { get; init; }

    public int? TargetSdk { get; init; }

    /// <summary>Preinstalled in a read-only partition (also when updated from the Play Store).</summary>
    public bool IsSystem { get; init; }

    /// <summary>A system app with a newer version in /data/app. "Uninstall" removes only the update.</summary>
    public bool IsUpdatedSystem { get; init; }

    /// <summary>
    /// A system app removed for this user (<c>pm uninstall -k --user</c>). Still on the device; <c>pm install-existing</c>
    /// brings it back. Only in lists read with removed apps included.
    /// </summary>
    public bool IsRemoved { get; init; }

    public AppEnabledState EnabledState { get; init; }

    public bool IsEnabled => !IsRemoved && (EnabledState is AppEnabledState.Default or AppEnabledState.Enabled);

    /// <summary>Asleep until used (see <see cref="AppEnabledState.DisabledUntilUsed"/>). Neither enabled nor really disabled.</summary>
    public bool IsDormant => EnabledState == AppEnabledState.DisabledUntilUsed;

    /// <summary>
    /// Device-local time as Android prints it (no time zone in the output). For preinstalled apps it is often the
    /// build's placeholder date (Samsung: 2022-01-01 01:00), not a real install date.
    /// </summary>
    public DateTime? FirstInstallTime { get; init; }

    public DateTime? LastUpdateTime { get; init; }

    /// <summary>Who installed it, e.g. "com.android.vending" (Play Store); null for preinstalled apps and adb installs.</summary>
    public string? InstallerPackageName { get; init; }

    /// <summary>"base" plus config/feature splits. More than one entry means export needs all of them.</summary>
    public IReadOnlyList<string> Splits { get; init; } = [];

    /// <summary>Size of the app itself (APKs, compiled code), from diskstats. Null when Android hasn't measured it yet.</summary>
    public long? AppBytes { get; init; }

    public long? DataBytes { get; init; }

    public long? CacheBytes { get; init; }
}

/// <summary>Sizes from <c>dumpsys diskstats</c>. Android refreshes them about once a day, so they can be a bit old.</summary>
public sealed record AppSize(long AppBytes, long DataBytes, long CacheBytes);

/// <summary>Outcome of a <c>pm</c> command. <c>pm</c> reports results as text, the exit code isn't reliable over adb.</summary>
public sealed record PmResult(bool Succeeded, string? FailureCode, string? Message)
{
    public static PmResult Success { get; } = new(true, null, null);
}

/// <summary>A <c>pm</c> command that reported a failure. <see cref="FailureCode"/> is e.g. "DELETE_FAILED_DEVICE_POLICY_MANAGER".</summary>
public sealed class AppOperationException : IOException
{
    public AppOperationException()
    {
    }

    public AppOperationException(string message)
        : base(message)
    {
    }

    public AppOperationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AppOperationException(string? failureCode, string message)
        : base(message) => FailureCode = failureCode;

    public string? FailureCode { get; }
}
