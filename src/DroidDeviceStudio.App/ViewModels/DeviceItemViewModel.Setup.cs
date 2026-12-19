using System.Globalization;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// "Setup &amp; account" on the device page: what binds the phone to someone (Google account, company, Knox Guard,
/// carrier) and whether it is set up and locked. The Android counterpart to an activation status, mostly for buying
/// and selling used phones.
/// </summary>
public sealed partial class DeviceItemViewModel
{
    private (SetupInfo Setup, SecurityInfo? Security)? SetupState
        => Feature(Features.SetupStatus).IsEnabled && Details?.Setup is { } setup ? (setup, Details.Security) : null;

    public bool HasSetup => SetupState is not null;

    private SecurityLevel SetupOverall => SetupState is { } s ? Overall(s.Setup, s.Security) : SecurityLevel.Unknown;

    public bool IsSetupGood => SetupOverall == SecurityLevel.Good;

    public bool IsSetupWarning => SetupOverall == SecurityLevel.Warning;

    public string SetupSummary => SetupState is { } s ? Summary(s.Setup, s.Security) : "";

    public IReadOnlyList<SecurityItemViewModel> SetupItems => SetupState is { } s ? BuildSetupItems(s.Setup, s.Security) : [];

    internal static SecurityLevel Overall(SetupInfo setup, SecurityInfo? security)
    {
        var levels = BuildSetupItems(setup, security).Select(i => i.Level).ToList();
        return levels.Contains(SecurityLevel.Warning) ? SecurityLevel.Warning
            : levels.Contains(SecurityLevel.Notice) ? SecurityLevel.Notice
            : levels.Contains(SecurityLevel.Good) ? SecurityLevel.Good
            : SecurityLevel.Unknown;
    }

    internal static string Summary(SetupInfo setup, SecurityInfo? security) => Overall(setup, security) switch
    {
        SecurityLevel.Warning => Strings.SetupSummaryBound,
        _ when setup.SetupComplete == false => Strings.SetupSummaryNotSetUp,
        _ when security?.FrpLevel == SecurityLevel.Notice => Strings.SetupSummaryAccount,
        SecurityLevel.Good or SecurityLevel.Notice => Strings.SetupSummaryFree,
        _ => Strings.SecuritySummaryUnknown,
    };

    internal static IReadOnlyList<SecurityItemViewModel> BuildSetupItems(SetupInfo setup, SecurityInfo? security)
    {
        var items = new List<SecurityItemViewModel>();
        if (setup.SetupComplete is { } complete)
        {
            items.Add(complete
                ? new(Strings.SetupWizard, Strings.SetupWizardDone, Strings.SetupWizardDoneExplanation, SecurityLevel.Good)
                : new(Strings.SetupWizard, Strings.SetupWizardOpen, Strings.SetupWizardOpenExplanation, SecurityLevel.Notice));
        }

        if (security is { } s)
        {
            items.Add(s.GoogleAccounts switch
            {
                null => new(Strings.SecurityFrp, Strings.SecurityUnknown, Strings.SecurityUnknownExplanation, SecurityLevel.Unknown),
                > 0 and var n => new(Strings.SecurityFrp,
                    n == 1 ? Strings.SecurityFrpActiveOne : string.Format(CultureInfo.CurrentCulture, Formats.SecurityFrpActiveMany, n),
                    WithSamsung(Strings.SecurityFrpActiveExplanation, s), SecurityLevel.Notice),
                _ => new(Strings.SecurityFrp, Strings.SecurityFrpInactive, WithSamsung(Strings.SecurityFrpInactiveExplanation, s), s.FrpLevel),
            });
        }

        switch (setup.KnoxGuard)
        {
            case KnoxGuardState.Active:
                items.Add(new(Strings.SetupKnoxGuard, Strings.SetupKnoxGuardActive, Strings.SetupKnoxGuardActiveExplanation, SecurityLevel.Warning));
                break;
            case KnoxGuardState.Locked:
                items.Add(new(Strings.SetupKnoxGuard, Strings.SetupKnoxGuardLocked, Strings.SetupKnoxGuardLockedExplanation, SecurityLevel.Warning));
                break;
        }

        switch (setup.Management)
        {
            case DeviceManagement.None:
                items.Add(new(Strings.SetupManagement, Strings.SetupManagementNone, Strings.SetupManagementNoneExplanation, SecurityLevel.Good));
                break;
            case DeviceManagement.Company:
                items.Add(new(Strings.SetupManagement, Strings.SetupManagementCompany, Strings.SetupManagementCompanyExplanation, SecurityLevel.Warning));
                break;
            case DeviceManagement.WorkProfile:
                items.Add(new(Strings.SetupManagement, Strings.SetupManagementWork, Strings.SetupManagementWorkExplanation, SecurityLevel.Notice));
                break;
        }

        switch (setup.ScreenLock)
        {
            case ScreenLockType.None:
                items.Add(new(Strings.SetupScreenLock, Strings.SetupScreenLockNone, Strings.SetupScreenLockNoneExplanation, SecurityLevel.Notice));
                break;
            case ScreenLockType.Pin or ScreenLockType.Pattern or ScreenLockType.Password:
                var type = setup.ScreenLock switch
                {
                    ScreenLockType.Pin => Strings.SetupScreenLockPin,
                    ScreenLockType.Pattern => Strings.SetupScreenLockPattern,
                    _ => Strings.SetupScreenLockPassword,
                };
                items.Add(new(Strings.SetupScreenLock, type, Strings.SetupScreenLockSetExplanation, SecurityLevel.Good));
                break;
        }

        for (var i = 0; i < setup.Sims.Count; i++)
        {
            var label = setup.Sims.Count == 1 ? Strings.SetupSim : string.Format(CultureInfo.CurrentCulture, Formats.SetupSimSlot, i + 1);
            items.Add(setup.Sims[i] switch
            {
                SimSlotState.Absent => new(label, Strings.SetupSimAbsent, Strings.SetupSimAbsentExplanation, SecurityLevel.Good),
                SimSlotState.Ready => new(label, Strings.SetupSimReady, Strings.SetupSimReadyExplanation, SecurityLevel.Good),
                SimSlotState.PinRequired => new(label, Strings.SetupSimPin, Strings.SetupSimPinExplanation, SecurityLevel.Notice),
                SimSlotState.PukRequired => new(label, Strings.SetupSimPuk, Strings.SetupSimPukExplanation, SecurityLevel.Notice),
                SimSlotState.NetworkLocked => new(label, Strings.SetupSimNetworkLocked, Strings.SetupSimNetworkLockedExplanation, SecurityLevel.Warning),
                SimSlotState.Disabled => new(label, Strings.SetupSimDisabled, Strings.SetupSimDisabledExplanation, SecurityLevel.Warning),
                _ => new(label, Strings.SecurityUnknown, Strings.SecurityUnknownExplanation, SecurityLevel.Unknown),
            });
        }

        return items;

        static string WithSamsung(string text, SecurityInfo s) => s.SamsungAccount == true ? text + " " + Strings.SecurityFrpSamsungAccount : text;
    }
}
