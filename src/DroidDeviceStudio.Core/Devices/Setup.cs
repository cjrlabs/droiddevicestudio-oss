namespace DroidDeviceStudio.Core.Devices;

public enum ScreenLockType
{
    Unknown,
    None,
    Pattern,
    Pin,
    Password,
}

/// <summary>A SIM slot as Android reports it (<c>gsm.sim.state</c>, one value per slot).</summary>
public enum SimSlotState
{
    Unknown,
    Absent,

    /// <summary>Inserted and working (READY / LOADED).</summary>
    Ready,

    /// <summary>Waiting for the SIM PIN.</summary>
    PinRequired,

    /// <summary>SIM PIN entered wrong too often: the PUK from the carrier is needed.</summary>
    PukRequired,

    /// <summary>The phone refuses this carrier's SIM: a carrier lock (SIM lock).</summary>
    NetworkLocked,

    /// <summary>The SIM card is permanently disabled (PUK entered wrong too often) or blocked by the carrier.</summary>
    Disabled,

    /// <summary>Still starting, or another state (card error).</summary>
    NotReady,
}

public enum DeviceManagement
{
    Unknown,
    None,

    /// <summary>A device owner: a company (or school) manages the whole phone and can lock or erase it.</summary>
    Company,

    /// <summary>A profile owner: a work profile next to the private apps.</summary>
    WorkProfile,
}

/// <summary>Samsung Knox Guard (<c>knox.kg.state</c>): the lock for phones bought on credit or lent by a company.</summary>
public enum KnoxGuardState
{
    /// <summary>Not a Samsung phone, or nothing reported.</summary>
    Unknown,

    /// <summary>Not enrolled, or released (Prenormal, Completed).</summary>
    Free,

    /// <summary>Enrolled: the provider can lock the phone (Active, Checking).</summary>
    Active,

    /// <summary>Locked by the provider.</summary>
    Locked,
}

/// <summary>"Setup &amp; account": the Android counterpart to an activation status. Read as the shell user, nothing personal.</summary>
public sealed record SetupInfo
{
    /// <summary>The setup wizard was finished (<c>user_setup_complete</c>).</summary>
    public bool? SetupComplete { get; init; }

    public ScreenLockType ScreenLock { get; init; }

    /// <summary>One entry per SIM slot; empty when unreadable.</summary>
    public IReadOnlyList<SimSlotState> Sims { get; init; } = [];

    public DeviceManagement Management { get; init; }

    public KnoxGuardState KnoxGuard { get; init; }
}

public static class SetupParsers
{
    /// <summary>
    /// One shell call, "key=value" lines. Only the type of the screen lock is read (never anything about the code),
    /// and owner lines only name the managing app.
    /// </summary>
    public const string Command =
        "echo \"setup=$(settings get secure user_setup_complete 2>/dev/null)\"; "
        + "echo \"sim=$(getprop gsm.sim.state)\"; "
        + "echo \"lock=$(dumpsys lock_settings 2>/dev/null | grep -m1 'CredentialType' | sed 's/.*: *//')\"; "
        + "echo \"kg=$(getprop knox.kg.state)\"; "
        + "echo \"owners=$(dpm list-owners 2>/dev/null | tr '\\n' ' ')\"";

    public static SetupInfo Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }

        return new SetupInfo
        {
            SetupComplete = values.GetValueOrDefault("setup") switch
            {
                "1" => true,
                "0" => false,
                _ => null,
            },
            ScreenLock = values.GetValueOrDefault("lock")?.ToUpperInvariant() switch
            {
                "NONE" => ScreenLockType.None,
                "PATTERN" => ScreenLockType.Pattern,
                "PIN" => ScreenLockType.Pin,
                "PASSWORD" or "PASSWORD_OR_PIN" => ScreenLockType.Password,
                _ => ScreenLockType.Unknown,
            },
            Sims = ParseSims(values.GetValueOrDefault("sim")),
            Management = ParseOwners(values.GetValueOrDefault("owners")),
            KnoxGuard = values.GetValueOrDefault("kg")?.ToUpperInvariant() switch
            {
                "PRENORMAL" or "COMPLETED" => KnoxGuardState.Free,
                "ACTIVE" or "CHECKING" => KnoxGuardState.Active,
                "LOCKED" => KnoxGuardState.Locked,
                _ => KnoxGuardState.Unknown,
            },
        };
    }

    /// <summary>"ABSENT,LOADED": one value per slot. All empty means unreadable.</summary>
    private static SimSlotState[] ParseSims(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var slots = value.Split(',').Select(s => s.Trim().ToUpperInvariant() switch
        {
            "ABSENT" => SimSlotState.Absent,
            "READY" or "LOADED" or "IMSI" => SimSlotState.Ready,
            "PIN_REQUIRED" => SimSlotState.PinRequired,
            "PUK_REQUIRED" => SimSlotState.PukRequired,
            "NETWORK_LOCKED" => SimSlotState.NetworkLocked,
            "PERM_DISABLED" or "CARD_RESTRICTED" => SimSlotState.Disabled,
            "" or "UNKNOWN" => SimSlotState.Unknown,
            _ => SimSlotState.NotReady,
        }).ToArray();
        return slots.All(s => s == SimSlotState.Unknown) ? [] : slots;
    }

    /// <summary>"No owners" or "User 0: admin=com.example/.Receiver,DeviceOwner" (ProfileOwner for a work profile).</summary>
    private static DeviceManagement ParseOwners(string? value)
    {
        if (value is null)
        {
            return DeviceManagement.Unknown;
        }

        if (value.Contains("DeviceOwner", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceManagement.Company;
        }

        if (value.Contains("ProfileOwner", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceManagement.WorkProfile;
        }

        return value.Contains("no owners", StringComparison.OrdinalIgnoreCase) || value.Length == 0 ? DeviceManagement.None : DeviceManagement.Unknown;
    }
}
