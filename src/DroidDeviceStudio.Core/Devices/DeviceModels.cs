namespace DroidDeviceStudio.Core.Devices;

/// <summary>What the app can currently do with a connected device.</summary>
public enum DeviceState
{
    /// <summary>Just seen, the first property query is running.</summary>
    Connecting,

    /// <summary>USB debugging allowed: everything over adb works.</summary>
    Ready,

    /// <summary>"Allow USB debugging?" not confirmed on the device yet (or declined).</summary>
    Unauthorized,

    /// <summary>adb is exchanging keys with the device; usually turns into Ready or Unauthorized within seconds.</summary>
    Authorizing,

    /// <summary>adb sees the device but it doesn't answer (cable, adbd hanging, booting).</summary>
    Offline,

    /// <summary>Booted into recovery with adb support (custom recoveries, some stock ones).</summary>
    Recovery,

    /// <summary>Recovery's "Apply update from ADB" mode.</summary>
    Sideload,

    /// <summary>Bootloader / fastboot mode (seen by fastboot.exe, not by adb).</summary>
    Fastboot,

    /// <summary>We sent a reboot; the device is expected to go away and come back.</summary>
    Restarting,

    /// <summary>
    /// Restarted and not unlocked since ("before first unlock"): adb works, but the user's data (files, photos,
    /// accounts, app data, the companion) stays encrypted until the phone is unlocked once.
    /// </summary>
    Locked,

    /// <summary>Property query failed (see <see cref="DeviceSnapshot.Error"/>).</summary>
    Error,
}

public enum DeviceConnection
{
    Usb,

    /// <summary>Wireless debugging (serial is ip:port or an mDNS name).</summary>
    Network,
}

/// <summary>
/// Immutable summary of a device, cheap enough to refresh on every state change. Detail values
/// (IMEI, battery, storage …) are read on demand by the device info service, not kept here.
/// </summary>
public sealed record DeviceSnapshot
{
    /// <summary>adb serial. On Samsung it is the real serial number: personal data, never log it unmasked.</summary>
    public required string Serial { get; init; }

    public required DeviceConnection Connection { get; init; }

    public required DeviceState State { get; init; }

    /// <summary>ro.product.brand, e.g. "samsung", "google".</summary>
    public string? Brand { get; init; }

    /// <summary>ro.product.manufacturer, e.g. "samsung", "Google".</summary>
    public string? Manufacturer { get; init; }

    /// <summary>ro.product.model, e.g. "SM-F721B", "Pixel 7".</summary>
    public string? Model { get; init; }

    /// <summary>Marketing name the device itself reports (Samsung/Xiaomi), e.g. "Galaxy Z Flip4". Null if none.</summary>
    public string? MarketName { get; init; }

    /// <summary>ro.build.version.release, e.g. "16".</summary>
    public string? AndroidVersion { get; init; }

    public int? Sdk { get; init; }

    /// <summary>ro.product.device (code name), e.g. "b4q".</summary>
    public string? CodeName { get; init; }

    /// <summary>Technical error text for <see cref="DeviceState.Error"/> (shown under "Show details").</summary>
    public string? Error { get; init; }

    public bool IsReady => State == DeviceState.Ready;

    /// <summary>Best name to show: marketing name, else model, else nothing (the UI falls back to a generic label).</summary>
    public string? DisplayName => MarketName ?? Model;
}

public enum DeviceChangeKind
{
    Added,
    Updated,
    Removed,
}

public sealed class DeviceChangedEventArgs(DeviceChangeKind kind, DeviceSnapshot device) : EventArgs
{
    public DeviceChangeKind Kind { get; } = kind;

    /// <summary>The new snapshot (for <see cref="DeviceChangeKind.Removed"/>: the last known one).</summary>
    public DeviceSnapshot Device { get; } = device;
}

/// <summary>Tracks attached devices (adb and fastboot).</summary>
public interface IDeviceManager : IAsyncDisposable
{
    /// <summary>Current devices, in attach order. Thread-safe, immutable snapshot.</summary>
    IReadOnlyList<DeviceSnapshot> Devices { get; }

    /// <summary>
    /// Raised on a background thread, in order. UI code must marshal to the UI thread and must
    /// not block the handler.
    /// </summary>
    event EventHandler<DeviceChangedEventArgs>? DeviceChanged;

    /// <summary>Starts watching. Already attached devices are reported as added.</summary>
    void Start();

    /// <summary>Reads the device's properties again.</summary>
    void Refresh(string serial);

    /// <summary>
    /// Call right before sending a reboot: the device stays listed as <see cref="DeviceState.Restarting"/>
    /// while it is away (up to <c>RestartTimeout</c>). Returns false if the device never left within
    /// <c>RestartLeaveTimeout</c>, so the UI can enable its buttons again and say so.
    /// </summary>
    Task<bool> ExpectRestartAsync(string serial, CancellationToken cancellationToken = default);
}
