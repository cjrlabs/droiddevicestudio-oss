using System.Globalization;
using DroidDeviceStudio.App.Resources;
using DroidDeviceStudio.Core.Capabilities;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// A feature as the UI shows it: hidden, disabled with a reason, or usable. Views bind to these three values
/// instead of checking brands, versions or the expert mode themselves.
/// </summary>
public sealed record FeatureState(bool IsVisible, bool IsEnabled, string? Reason)
{
    public static readonly FeatureState Hidden = new(false, false, null);

    public bool HasReason => Reason is not null;

    public static FeatureState For(Capability capability, CapabilityContext context)
    {
        var status = CapabilityEvaluator.Evaluate(capability, context);
        return status.IsAvailable ? new(true, true, null)
            : status.IsHidden ? Hidden
            : new(true, false, Describe(status));
    }

    /// <summary>One plain sentence: what's missing and, where possible, what to do.</summary>
    public static string? Describe(CapabilityStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status.Reason switch
        {
            null or UnavailableReason.OtherVendor or UnavailableReason.ExpertModeOff => null,
            UnavailableReason.DeviceBusy => Strings.CapabilityDeviceBusy,
            UnavailableReason.NotAuthorized => Strings.CapabilityNotAuthorized,
            UnavailableReason.NotResponding => Strings.CapabilityNotResponding,
            UnavailableReason.NotInAndroid => Strings.CapabilityNotInAndroid,
            UnavailableReason.DeviceError => Strings.CapabilityDeviceError,
            UnavailableReason.NeedsRoot => Strings.CapabilityNeedsRoot,
            UnavailableReason.NeedsCompanion => Strings.CapabilityNeedsCompanion,
            UnavailableReason.AndroidTooOld => string.Format(CultureInfo.CurrentCulture, Formats.CapabilityAndroidTooOld, AndroidName(status.RequiredSdk)),
            _ => null,
        };
    }

    private static string AndroidName(int? sdk) => sdk switch
    {
        null => "?",
        { } level when AndroidVersions.ForSdk(level) is { } name => name,
        { } level => string.Format(CultureInfo.CurrentCulture, Formats.CapabilityApiLevel, level),
    };
}
