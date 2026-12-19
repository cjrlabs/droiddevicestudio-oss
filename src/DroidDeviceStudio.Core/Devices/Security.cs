namespace DroidDeviceStudio.Core.Devices;

public enum BootloaderState
{
    Unknown,
    Locked,
    Unlocked,
}

/// <summary>Android Verified Boot result of this boot (<c>ro.boot.verifiedbootstate</c>).</summary>
public enum VerifiedBootState
{
    Unknown,

    /// <summary>Checked against the manufacturer's key: the system is original.</summary>
    Green,

    /// <summary>Checked against a user-installed key (custom ROM with relocked bootloader).</summary>
    Yellow,

    /// <summary>Not checked: bootloader unlocked, anything could be running.</summary>
    Orange,

    /// <summary>Check failed (device usually refuses to boot; seen only on broken devices).</summary>
    Red,
}

/// <summary>How a <see cref="SecurityInfo"/> item reads at a glance.</summary>
public enum SecurityLevel
{
    /// <summary>As it left the factory, nothing to do.</summary>
    Good,

    /// <summary>Worth knowing (e.g. FRP active before a sale), not a fault.</summary>
    Notice,

    /// <summary>Changed from factory state or a risk (unlocked, rooted, Knox tripped).</summary>
    Warning,

    Unknown,
}

/// <summary>
/// Security state of the device for the device page. Everything readable as the shell user without root; unknown
/// stays null instead of guessed.
/// </summary>
public sealed record SecurityInfo
{
    public BootloaderState Bootloader { get; init; }

    public VerifiedBootState VerifiedBoot { get; init; }

    /// <summary>"OEM unlocking" in developer options. Most devices (Samsung, Pixel) don't expose it to the shell: null.</summary>
    public bool? OemUnlockAllowed { get; init; }

    /// <summary>An <c>su</c> binary on the PATH. Hidden root (Magisk with hiding) is not detectable without root.</summary>
    public bool SuFound { get; init; }

    /// <summary>Engineering/userdebug build or test keys: not a normal retail firmware.</summary>
    public bool IsDebugBuild { get; init; }

    /// <summary>"Enforcing", "Permissive"; null when unreadable.</summary>
    public string? SelinuxMode { get; init; }

    /// <summary>Samsung Knox warranty bit (<c>ro.boot.warranty_bit</c>): true = tripped forever (unofficial software was booted).</summary>
    public bool? KnoxTripped { get; init; }

    /// <summary>File- or full-disk encryption active.</summary>
    public bool? Encrypted { get; init; }

    /// <summary>Google accounts of the main user. One or more → Factory Reset Protection after a reset.</summary>
    public int? GoogleAccounts { get; init; }

    /// <summary>A Samsung account is signed in → Samsung Reactivation Lock is possible (whether it's on can't be read).</summary>
    public bool? SamsungAccount { get; init; }

    public bool LooksRooted => SuFound;

    public SecurityLevel BootloaderLevel => Bootloader switch
    {
        BootloaderState.Locked => SecurityLevel.Good,
        BootloaderState.Unlocked => SecurityLevel.Warning,
        _ => SecurityLevel.Unknown,
    };

    public SecurityLevel VerifiedBootLevel => VerifiedBoot switch
    {
        VerifiedBootState.Green => SecurityLevel.Good,
        VerifiedBootState.Yellow or VerifiedBootState.Orange or VerifiedBootState.Red => SecurityLevel.Warning,
        _ => SecurityLevel.Unknown,
    };

    public SecurityLevel RootLevel => LooksRooted || IsDebugBuild ? SecurityLevel.Warning : SecurityLevel.Good;

    public SecurityLevel SelinuxLevel => SelinuxMode switch
    {
        null => SecurityLevel.Unknown,
        _ when SelinuxMode.Equals("Enforcing", StringComparison.OrdinalIgnoreCase) => SecurityLevel.Good,
        _ => SecurityLevel.Warning,
    };

    public SecurityLevel KnoxLevel => KnoxTripped switch
    {
        false => SecurityLevel.Good,
        true => SecurityLevel.Warning,
        null => SecurityLevel.Unknown,
    };

    /// <summary>FRP isn't good or bad: it protects the owner, but blocks a buyer. So "notice" when active.</summary>
    public SecurityLevel FrpLevel => GoogleAccounts switch
    {
        null => SecurityLevel.Unknown,
        > 0 => SecurityLevel.Notice,
        _ => SamsungAccount == true ? SecurityLevel.Notice : SecurityLevel.Good,
    };

    /// <summary>The worst of all items, for the summary line.</summary>
    public SecurityLevel Overall
    {
        get
        {
            SecurityLevel[] levels = [BootloaderLevel, VerifiedBootLevel, RootLevel, SelinuxLevel, KnoxLevel];
            return levels.Contains(SecurityLevel.Warning) ? SecurityLevel.Warning
                : levels.All(l => l == SecurityLevel.Unknown) ? SecurityLevel.Unknown
                : SecurityLevel.Good;
        }
    }
}

public static class SecurityParsers
{
    /// <summary>
    /// SELinux mode and su in one shell call: "selinux=Enforcing" and "su=/system/bin/su" (empty when absent).
    /// </summary>
    public const string ExtraCommand = "echo \"selinux=$(getenforce 2>/dev/null)\"; echo \"su=$(command -v su 2>/dev/null)\"";

    /// <summary>
    /// The account list without the account names (e-mail addresses): they are cut on the device and never reach
    /// the PC or the command log. Leaves "User …:", "Accounts: N" and "Account {type=…}" lines.
    /// </summary>
    public const string AccountsCommand = "dumpsys account | grep -E '^User |^  Accounts:|^    Account \\{' | sed 's/name=[^,]*, //'";

    public static SecurityInfo Parse(IReadOnlyDictionary<string, string> props, string extraOutput, string? accountsOutput)
    {
        ArgumentNullException.ThrowIfNull(props);
        ArgumentNullException.ThrowIfNull(extraOutput);
        var extra = ReadKeyValues(extraOutput);
        var (google, samsung) = accountsOutput is null ? ((int?)null, (bool?)null) : ParseAccounts(accountsOutput);

        return new SecurityInfo
        {
            Bootloader = ParseBootloader(props),
            VerifiedBoot = Get(props, "ro.boot.verifiedbootstate")?.ToUpperInvariant() switch
            {
                "GREEN" => VerifiedBootState.Green,
                "YELLOW" => VerifiedBootState.Yellow,
                "ORANGE" => VerifiedBootState.Orange,
                "RED" => VerifiedBootState.Red,
                _ => VerifiedBootState.Unknown,
            },
            OemUnlockAllowed = Get(props, "sys.oem_unlock_allowed") switch
            {
                "1" => true,
                "0" => false,
                _ => null,
            },
            SuFound = extra.GetValueOrDefault("su") is { Length: > 0 } su && su.Contains("su", StringComparison.Ordinal),
            IsDebugBuild = Get(props, "ro.debuggable") == "1"
                || Get(props, "ro.build.type") is "eng" or "userdebug"
                || Get(props, "ro.build.tags")?.Contains("test-keys", StringComparison.Ordinal) == true,
            SelinuxMode = extra.GetValueOrDefault("selinux") is { Length: > 0 } mode ? mode : null,
            KnoxTripped = (Get(props, "ro.boot.warranty_bit") ?? Get(props, "ro.warranty_bit")) switch
            {
                "0" => false,
                "1" => true,
                _ => null,
            },
            Encrypted = Get(props, "ro.crypto.state") switch
            {
                "encrypted" => true,
                "unencrypted" => false,
                _ => null,
            },
            GoogleAccounts = google,
            SamsungAccount = samsung,
        };
    }

    /// <summary>
    /// Accounts of the first user block (user 0, the owner: FRP belongs to it). Returns Google account count and
    /// whether a Samsung account (com.osp.app.signin) exists.
    /// </summary>
    public static (int? GoogleAccounts, bool? SamsungAccount) ParseAccounts(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var google = 0;
        var samsung = false;
        var users = 0;
        var seenList = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("User ", StringComparison.Ordinal))
            {
                if (++users > 1)
                {
                    break;
                }

                continue;
            }

            var trimmed = line.Trim();
            if (trimmed.StartsWith("Accounts:", StringComparison.Ordinal))
            {
                seenList = true;
            }
            else if (trimmed.StartsWith("Account {", StringComparison.Ordinal))
            {
                var type = trimmed.Contains("type=", StringComparison.Ordinal) ? trimmed[(trimmed.IndexOf("type=", StringComparison.Ordinal) + 5)..].TrimEnd('}').Trim() : "";
                google += type == "com.google" ? 1 : 0;
                samsung |= type == "com.osp.app.signin";
            }
        }

        return seenList ? (google, samsung) : (null, null);
    }

    /// <summary>
    /// ro.boot.flash.locked (Qualcomm, Pixel) or ro.boot.vbmeta.device_state (AVB 2). An orange boot state also
    /// means unlocked even when both are missing.
    /// </summary>
    private static BootloaderState ParseBootloader(IReadOnlyDictionary<string, string> props)
    {
        var flash = Get(props, "ro.boot.flash.locked");
        var vbmeta = Get(props, "ro.boot.vbmeta.device_state");
        if (flash == "0" || vbmeta == "unlocked" || Get(props, "ro.boot.verifiedbootstate") == "orange")
        {
            return BootloaderState.Unlocked;
        }

        return flash == "1" || vbmeta == "locked" ? BootloaderState.Locked : BootloaderState.Unknown;
    }

    private static string? Get(IReadOnlyDictionary<string, string> props, string key)
        => props.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    private static Dictionary<string, string> ReadKeyValues(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n'))
        {
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }

        return values;
    }
}
