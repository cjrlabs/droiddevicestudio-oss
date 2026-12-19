namespace DroidDeviceStudio.Core.Devices;

/// <summary>What happened when the PC asked the phone to erase itself.</summary>
public enum WipeOutcome
{
    /// <summary>The phone accepted and restarts into the reset.</summary>
    Started,

    /// <summary>The phone doesn't let an app erase it (Android 14+ for plain device admins, some vendors): reset on the phone instead.</summary>
    NotAllowed,

    Failed,
}

/// <summary>Which settings page the PC could open on the phone for a reset there.</summary>
public enum ResetScreen
{
    /// <summary>Samsung: the "Reset" list with "Factory data reset".</summary>
    ResetList,

    /// <summary>"System" (Pixel and others): "Reset options" is in there.</summary>
    System,

    /// <summary>Only the start page of the settings.</summary>
    Settings,
}

/// <summary>What the user should know before erasing.</summary>
/// <param name="GoogleAccounts">Null if unknown. More than 0: the phone asks for one of them after the reset (FRP).</param>
/// <param name="SamsungAccount">Samsung's reactivation lock asks for the Samsung account too.</param>
public sealed record WipeCheck(int? GoogleAccounts, bool? SamsungAccount)
{
    public bool HasAccountLock => GoogleAccounts > 0 || SamsungAccount == true;
}
