using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Capabilities;

/// <summary>Vendors a feature can be limited to. Matched on ro.product.brand / manufacturer.</summary>
public enum Vendor
{
    Samsung,
    Google,
    Xiaomi,
}

/// <summary>
/// What a feature needs. Everything defaults to "not needed" except a ready adb connection (USB debugging
/// allowed, Android running), which almost every feature requires.
/// </summary>
public sealed record CapabilityRequirements
{
    /// <summary>Device must be in <see cref="DeviceState.Ready"/>. False for features that also work in recovery or fastboot.</summary>
    public bool ReadyDevice { get; init; } = true;

    /// <summary>Lowest Android API level (e.g. 21 = Android 5.0).</summary>
    public int? MinSdk { get; init; }

    public bool Root { get; init; }

    public bool Companion { get; init; }

    /// <summary>Only shown when the expert mode is on. Hidden otherwise, not just disabled.</summary>
    public bool ExpertMode { get; init; }

    /// <summary>Only for these vendors. Hidden on others: a Samsung-only action means nothing on a Pixel.</summary>
    public IReadOnlyList<Vendor>? Vendors { get; init; }
}

/// <summary>A feature and its requirements. <see cref="Id"/> is stable (logs, tests), not shown to users.</summary>
public sealed record Capability(string Id, CapabilityRequirements Requires);

/// <summary>Why a feature can't be used right now, most fundamental first. The UI turns this into a sentence.</summary>
public enum UnavailableReason
{
    /// <summary>Feature is for other vendors (hidden).</summary>
    OtherVendor,

    /// <summary>Expert mode is off (hidden).</summary>
    ExpertModeOff,

    /// <summary>The device is still being read or is restarting: wait.</summary>
    DeviceBusy,

    /// <summary>"Allow USB debugging?" not confirmed.</summary>
    NotAuthorized,

    /// <summary>adb sees the device but it doesn't answer.</summary>
    NotResponding,

    /// <summary>Recovery, sideload or fastboot: restart into Android first.</summary>
    NotInAndroid,

    AndroidTooOld,

    NeedsRoot,

    NeedsCompanion,

    /// <summary>Reading the device failed; see the device's error details.</summary>
    DeviceError,
}

/// <summary>Result of <see cref="CapabilityEvaluator.Evaluate"/>.</summary>
public sealed record CapabilityStatus
{
    public static readonly CapabilityStatus Available = new();

    public UnavailableReason? Reason { get; init; }

    /// <summary>For <see cref="UnavailableReason.AndroidTooOld"/>: the API level needed.</summary>
    public int? RequiredSdk { get; init; }

    public bool IsAvailable => Reason is null;

    /// <summary>Hidden features aren't shown at all; the others are shown disabled with their reason.</summary>
    public bool IsHidden => Reason is UnavailableReason.OtherVendor or UnavailableReason.ExpertModeOff;
}

/// <summary>Everything the evaluation looks at, per device (services are per serial, no global "current device").</summary>
public sealed record CapabilityContext(DeviceSnapshot Device, bool ExpertMode, bool HasRoot = false, bool HasCompanion = false);

public static class CapabilityEvaluator
{
    /// <summary>
    /// Pure function. Order matters: hidden reasons first (nothing to explain), then the device state (fix that
    /// first), then the lasting limits (Android version, root, companion).
    /// </summary>
    public static CapabilityStatus Evaluate(Capability capability, CapabilityContext context)
    {
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentNullException.ThrowIfNull(context);
        var requires = capability.Requires;
        var device = context.Device;

        if (requires.Vendors is { Count: > 0 } vendors && !vendors.Any(v => IsVendor(device, v)))
        {
            return Unavailable(UnavailableReason.OtherVendor);
        }

        if (requires.ExpertMode && !context.ExpertMode)
        {
            return Unavailable(UnavailableReason.ExpertModeOff);
        }

        if (requires.ReadyDevice && device.State != DeviceState.Ready)
        {
            return Unavailable(device.State switch
            {
                DeviceState.Unauthorized or DeviceState.Authorizing => UnavailableReason.NotAuthorized,
                DeviceState.Offline => UnavailableReason.NotResponding,
                DeviceState.Recovery or DeviceState.Sideload or DeviceState.Fastboot => UnavailableReason.NotInAndroid,
                DeviceState.Error => UnavailableReason.DeviceError,
                _ => UnavailableReason.DeviceBusy,
            });
        }

        // Unknown SDK (property not readable) doesn't block: the command itself will report a real problem.
        if (requires.MinSdk is { } minSdk && device.Sdk is { } sdk && sdk < minSdk)
        {
            return new CapabilityStatus { Reason = UnavailableReason.AndroidTooOld, RequiredSdk = minSdk };
        }

        if (requires.Root && !context.HasRoot)
        {
            return Unavailable(UnavailableReason.NeedsRoot);
        }

        if (requires.Companion && !context.HasCompanion)
        {
            return Unavailable(UnavailableReason.NeedsCompanion);
        }

        return CapabilityStatus.Available;
    }

    public static bool IsVendor(DeviceSnapshot device, Vendor vendor)
    {
        ArgumentNullException.ThrowIfNull(device);
        return vendor switch
        {
            Vendor.Samsung => Samsung.IsSamsung(device.Brand, device.Manufacturer),
            Vendor.Google => Is(device, "google"),
            Vendor.Xiaomi => Is(device, "xiaomi") || Is(device, "redmi") || Is(device, "poco"),
            _ => false,
        };

        static bool Is(DeviceSnapshot d, string name)
            => string.Equals(d.Brand, name, StringComparison.OrdinalIgnoreCase)
               || string.Equals(d.Manufacturer, name, StringComparison.OrdinalIgnoreCase);
    }

    private static CapabilityStatus Unavailable(UnavailableReason reason) => new() { Reason = reason };
}
