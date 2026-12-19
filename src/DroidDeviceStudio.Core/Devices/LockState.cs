namespace DroidDeviceStudio.Core.Devices;

/// <summary>Detects "before first unlock" on devices with file-based encryption (Android 7+).</summary>
public static class LockState
{
    /// <summary>Only asked when the properties don't already say the user's storage is unlocked.</summary>
    public const string Command = "dumpsys user | grep -m1 'Started users state'";

    /// <summary>
    /// From getprop: the user's credential-encrypted storage is available (set after the first unlock). Devices
    /// without file-based encryption never set it, so its absence alone proves nothing.
    /// </summary>
    public static bool MayBeLocked(IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        return properties.Value("ro.crypto.type") == "file" && properties.Value("sys.user.0.ce_available") != "true";
    }

    /// <summary>"Started users state: [0=RUNNING_LOCKED]" → locked; "0=RUNNING_UNLOCKED" or anything else → not.</summary>
    public static bool IsLocked(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Contains("[0=RUNNING_LOCKED", StringComparison.Ordinal) || output.Contains(" 0=RUNNING_LOCKED", StringComparison.Ordinal);
    }
}
