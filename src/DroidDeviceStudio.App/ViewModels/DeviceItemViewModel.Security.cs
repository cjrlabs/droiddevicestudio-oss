using System.Globalization;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>One row of the security card: status dot, value and one plain sentence what it means.</summary>
public sealed record SecurityItemViewModel(string Label, string Value, string Explanation, SecurityLevel Level)
{
    public bool IsGood => Level == SecurityLevel.Good;

    public bool IsWarning => Level == SecurityLevel.Warning;
}

/// <summary>Security section of the device page.</summary>
public sealed partial class DeviceItemViewModel
{
    /// <summary>Older than this, the security update gets a hint to look for a newer one.</summary>
    private const int PatchOldMonths = 3;

    private SecurityInfo? Security => Feature(Features.SecurityStatus).IsEnabled ? Details?.Security : null;

    public bool HasSecurity => Security is not null;

    public bool IsSecurityGood => Security?.Overall == SecurityLevel.Good;

    public bool IsSecurityWarning => Security?.Overall == SecurityLevel.Warning;

    public string SecuritySummary => Security?.Overall switch
    {
        SecurityLevel.Good => Strings.SecuritySummaryGood,
        SecurityLevel.Warning => Strings.SecuritySummaryWarning,
        _ => Strings.SecuritySummaryUnknown,
    };

    public IReadOnlyList<SecurityItemViewModel> SecurityItems => Security is { } s ? BuildSecurityItems(s, Identity?.SecurityPatch, DateOnly.FromDateTime(DateTime.Today)) : [];

    internal static IReadOnlyList<SecurityItemViewModel> BuildSecurityItems(SecurityInfo s, DateOnly? patch, DateOnly today)
    {
        var items = new List<SecurityItemViewModel>
        {
            s.Bootloader switch
            {
                BootloaderState.Locked => new(Strings.SecurityBootloader, Strings.SecurityBootloaderLocked, Strings.SecurityBootloaderLockedExplanation, SecurityLevel.Good),
                BootloaderState.Unlocked => new(Strings.SecurityBootloader, Strings.SecurityBootloaderUnlocked, Strings.SecurityBootloaderUnlockedExplanation, SecurityLevel.Warning),
                _ => Unknown(Strings.SecurityBootloader),
            },
            s.VerifiedBoot switch
            {
                VerifiedBootState.Green => new(Strings.SecurityVerifiedBoot, Strings.SecurityBootGreen, Strings.SecurityBootGreenExplanation, SecurityLevel.Good),
                VerifiedBootState.Yellow => new(Strings.SecurityVerifiedBoot, Strings.SecurityBootYellow, Strings.SecurityBootYellowExplanation, SecurityLevel.Warning),
                VerifiedBootState.Orange => new(Strings.SecurityVerifiedBoot, Strings.SecurityBootOrange, Strings.SecurityBootOrangeExplanation, SecurityLevel.Warning),
                VerifiedBootState.Red => new(Strings.SecurityVerifiedBoot, Strings.SecurityBootRed, Strings.SecurityBootRedExplanation, SecurityLevel.Warning),
                _ => Unknown(Strings.SecurityVerifiedBoot),
            },
            s switch
            {
                { SuFound: true } => new(Strings.SecurityRoot, Strings.SecurityRootFound, Strings.SecurityRootFoundExplanation, SecurityLevel.Warning),
                { IsDebugBuild: true } => new(Strings.SecurityRoot, Strings.SecurityRootDebugBuild, Strings.SecurityRootDebugBuildExplanation, SecurityLevel.Warning),
                _ => new(Strings.SecurityRoot, Strings.SecurityRootNone, Strings.SecurityRootNoneExplanation, SecurityLevel.Good),
            },
        };

        // Only where the device reports it: Knox exists on Samsung only, OEM unlocking is hidden on most devices.
        if (s.KnoxTripped is { } tripped)
        {
            items.Add(tripped
                ? new(Strings.SecurityKnox, Strings.SecurityKnoxTripped, Strings.SecurityKnoxTrippedExplanation, SecurityLevel.Warning)
                : new(Strings.SecurityKnox, Strings.SecurityKnoxIntact, Strings.SecurityKnoxIntactExplanation, SecurityLevel.Good));
        }

        if (s.OemUnlockAllowed is { } allowed)
        {
            items.Add(allowed
                ? new(Strings.SecurityOemUnlock, Strings.SecurityOemUnlockAllowed, Strings.SecurityOemUnlockAllowedExplanation, SecurityLevel.Notice)
                : new(Strings.SecurityOemUnlock, Strings.SecurityOemUnlockNotAllowed, Strings.SecurityOemUnlockNotAllowedExplanation, SecurityLevel.Good));
        }

        items.Add(s.SelinuxLevel switch
        {
            SecurityLevel.Good => new(Strings.SecuritySelinux, Strings.SecuritySelinuxOn, Strings.SecuritySelinuxOnExplanation, SecurityLevel.Good),
            SecurityLevel.Warning => new(Strings.SecuritySelinux, Strings.SecuritySelinuxOff, Strings.SecuritySelinuxOffExplanation, SecurityLevel.Warning),
            _ => Unknown(Strings.SecuritySelinux),
        });

        if (s.Encrypted is { } encrypted)
        {
            items.Add(encrypted
                ? new(Strings.SecurityEncryption, Strings.SecurityEncrypted, Strings.SecurityEncryptedExplanation, SecurityLevel.Good)
                : new(Strings.SecurityEncryption, Strings.SecurityNotEncrypted, Strings.SecurityNotEncryptedExplanation, SecurityLevel.Warning));
        }

        if (patch is { } date)
        {
            var months = ((today.Year - date.Year) * 12) + today.Month - date.Month - (today.Day < date.Day ? 1 : 0);
            items.Add(months > PatchOldMonths
                ? new(Strings.SecurityPatch, LongDate(date), string.Format(CultureInfo.CurrentCulture, Formats.SecurityPatchOld, months), SecurityLevel.Notice)
                : new(Strings.SecurityPatch, LongDate(date), Strings.SecurityPatchRecentExplanation, SecurityLevel.Good));
        }

        return items;

        static SecurityItemViewModel Unknown(string label) => new(label, Strings.SecurityUnknown, Strings.SecurityUnknownExplanation, SecurityLevel.Unknown);
    }
}
