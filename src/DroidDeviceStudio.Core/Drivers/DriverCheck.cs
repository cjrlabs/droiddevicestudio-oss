using System.Globalization;

namespace DroidDeviceStudio.Core.Drivers;

/// <summary>
/// A present USB device node as Windows' device manager sees it. The description of an MTP interface is the
/// user's own device name ("Anna's Phone"): show it, never log it.
/// </summary>
/// <param name="InstanceId">"USB\VID_04E8&amp;PID_6860&amp;MI_01\6&amp;…".</param>
/// <param name="ProblemCode">Device manager problem code; null when the device works.</param>
/// <param name="IsAdbInterface">The interface is an ADB or fastboot interface (USB class FF/42/01 or FF/42/03).</param>
/// <param name="HasAdbDeviceInterface">
/// The driver registered the device interface adb.exe and fastboot.exe look for
/// (<see cref="DriverCheck.AdbInterfaceGuid"/>). Windows' generic WinUSB driver binds Samsung's ADB
/// interface without registering it: "ADB Interface, OK" in the device manager, invisible to adb.
/// </param>
/// <param name="ReportedName">The product name the device reports on the bus (USB iProduct, e.g. "Pixel 7"); set for whole devices, not interfaces.</param>
public sealed record UsbDeviceNode(string InstanceId, string? Description, int? ProblemCode, bool IsAdbInterface = false, bool HasAdbDeviceInterface = false, string? ReportedName = null);

/// <summary>Lists present USB device nodes (Windows: cfgmgr32).</summary>
public interface IUsbDeviceScanner
{
    IReadOnlyList<UsbDeviceNode> Scan();
}

public enum DriverProblem
{
    /// <summary>Code 28 (and 1): Windows has no driver for this interface.</summary>
    MissingDriver,

    /// <summary>Code 22: disabled in the device manager.</summary>
    Disabled,

    /// <summary>Anything else (10, 31, 43 …): the driver is there but doesn't start.</summary>
    Failed,

    /// <summary>A driver works, but not one adb can use (Windows' generic WinUSB without the ADB interface).</summary>
    NotUsableByAdb,
}

/// <param name="VendorId">USB vendor ID, e.g. 0x04E8 for Samsung.</param>
/// <param name="ProblemCode">Device manager problem code; 0 for <see cref="DriverProblem.NotUsableByAdb"/>.</param>
/// <param name="InstanceId">The interface's device instance ID, for the repair. Can identify the phone: never log it.</param>
public sealed record DriverIssue(string Vendor, ushort VendorId, string? Description, DriverProblem Problem, int ProblemCode, Uri DriverPage, string? InstanceId = null);

/// <summary>What a driver installation ended with.</summary>
public enum DriverInstallOutcome
{
    Installed,

    /// <summary>The user declined the Windows administrator prompt.</summary>
    Cancelled,

    /// <summary>The installer ran and reported an error (see the exit code).</summary>
    Failed,

    /// <summary>Done, but Windows only applies it after the phone is unplugged and plugged back in.</summary>
    InstalledReplug,
}

/// <summary>
/// The verification failed because the PC's clock is outside the certificate's validity (CERT_E_EXPIRED): the
/// file may be fine, the date and time of the PC are not.
/// </summary>
public sealed class DriverClockException : Exception
{
    public DriverClockException()
    {
    }

    public DriverClockException(string message)
        : base(message)
    {
    }

    public DriverClockException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Exit codes of the elevated helper (the app's own exe with an <c>--elevated-…</c> verb).</summary>
public static class ElevatedExitCodes
{
    public const int BadArguments = 9001;

    /// <summary>The copy in the admin-only folder didn't match size, SHA-256 or signature. Nothing was run.</summary>
    public const int Mismatch = 9002;

    /// <summary>The signature check failed because of the PC's clock.</summary>
    public const int ClockWrong = 9003;

    /// <summary>The device is gone or isn't an ADB interface without a problem code.</summary>
    public const int NotAnAdbInterface = 9004;

    /// <summary>Registered, but the restart of the interface didn't work: unplug and replug.</summary>
    public const int Replug = 9005;

    public const int Failed = 9006;
}

public sealed record DriverInstallResult(DriverInstallOutcome Outcome, int ExitCode);

/// <summary>Downloads and installs a manufacturer's USB driver (with the user's consent and a UAC prompt).</summary>
public interface IDriverInstaller
{
    /// <summary>"Samsung Android USB Driver 1.9.5.0".</summary>
    string DriverName { get; }

    /// <summary>Download size in bytes, to tell the user before they start.</summary>
    long DownloadSize { get; }

    bool CanInstall(DriverIssue issue);

    /// <summary>Downloads, verifies (size, SHA-256, publisher signature) and runs the installer elevated.</summary>
    /// <param name="progress">Download progress 0..1.</param>
    /// <exception cref="InvalidDataException">The download didn't match the pinned file. Nothing was run.</exception>
    /// <exception cref="DriverClockException">The signature couldn't be checked because of the PC's clock.</exception>
    Task<DriverInstallResult> InstallAsync(DriverIssue issue, IProgress<double>? progress, CancellationToken cancellationToken);
}

public static partial class DriverCheck
{
    /// <summary>ANDROID_USB_CLASS_ID: the device interface adb.exe and fastboot.exe enumerate on Windows.</summary>
    public static readonly Guid AdbInterfaceGuid = new("F72FE0D4-CBCB-407D-8814-9ED673D0DD6B");

    /// <summary>
    /// A USB interface instance ID as cfgmgr32 reports it ("USB\VID_04E8&amp;PID_6860&amp;MI_03\6&amp;1a2b3c&amp;0&amp;0003").
    /// The elevated helper only accepts these, so its argument can't name anything else.
    /// </summary>
    public static bool IsInterfaceInstanceId(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        return InterfaceInstanceId().IsMatch(instanceId);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^USB\\VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}(&MI_[0-9A-Fa-f]{2})?\\[A-Za-z0-9&_.]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex InterfaceInstanceId();

    /// <summary>Compatible IDs of ADB (protocol 1) and fastboot (protocol 3) interfaces.</summary>
    public static bool IsAdbCompatibleId(string compatibleId)
    {
        ArgumentNullException.ThrowIfNull(compatibleId);
        return compatibleId.Equals(@"USB\Class_ff&SubClass_42&Prot_01", StringComparison.OrdinalIgnoreCase)
            || compatibleId.Equals(@"USB\Class_ff&SubClass_42&Prot_03", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Android's list of OEM USB drivers; fallback for vendors without their own entry.</summary>
    public static readonly Uri OemDrivers = new("https://developer.android.com/studio/run/oem-usb");

    private sealed record Vendor(string Name, Uri Page, bool OnlyPhones);

    // USB vendor IDs of Android makers. OnlyPhones: the vendor also makes other USB hardware (printers,
    // drives, monitors), so only interfaces that look like a phone count.
    private static readonly Dictionary<ushort, Vendor> Vendors = new()
    {
        [0x04E8] = new("Samsung", new Uri("https://developer.samsung.com/android-usb-driver"), true),
        [0x18D1] = new("Google", new Uri("https://developer.android.com/studio/run/win-usb"), false),
        [0x2717] = new("Xiaomi", OemDrivers, false),
        [0x22B8] = new("Motorola", OemDrivers, false),
        [0x12D1] = new("Huawei", OemDrivers, true),
        [0x2A70] = new("OnePlus", OemDrivers, false),
        [0x22D9] = new("OPPO", OemDrivers, false),
        [0x2D95] = new("vivo", OemDrivers, false),
        [0x0FCE] = new("Sony", OemDrivers, true),
        [0x1004] = new("LG", OemDrivers, true),
        [0x0BB4] = new("HTC", OemDrivers, false),
        [0x17EF] = new("Lenovo", OemDrivers, true),
        [0x0B05] = new("ASUS", OemDrivers, true),
        [0x1949] = new("Amazon", OemDrivers, false),
        [0x2E04] = new("Nokia (HMD)", OemDrivers, false),
        [0x0E8D] = new("MediaTek", OemDrivers, false),
        [0x05C6] = new("Qualcomm", OemDrivers, false),
    };

    private static readonly Vendor UnknownVendor = new("Android", OemDrivers, false);

    private static readonly string[] PhoneWords = ["android", "adb", "mtp", "phone", "galaxy", "fastboot", "bootloader", "gadget", "composite"];

    /// <summary>"USB\VID_04E8&amp;PID_6860…" → 0x04E8.</summary>
    public static ushort? VendorIdOf(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        var at = instanceId.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        return at >= 0 && instanceId.Length >= at + 8
            && ushort.TryParse(instanceId.AsSpan(at + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vid)
            ? vid
            : null;
    }

    /// <summary>
    /// What Windows knows about a phone adb can't talk to yet (unauthorized): the maker from the USB vendor ID and the
    /// product name the phone reports. Matched by the USB serial number, which is the adb serial on a cable.
    /// <para>
    /// Product is null when it says nothing ("SAMSUNG_Android", a reference board like "KONA-HDK"). Serial numbers in
    /// it ("SN:1A2B3C4D") are removed. Google's vendor ID is shared by many AOSP-based devices (AYN Thor), so it only
    /// counts as Google for Pixel and Nexus.
    /// </para>
    /// </summary>
    public static (string? Vendor, string? Product) FindByUsbSerial(IEnumerable<UsbDeviceNode> nodes, string serial)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(serial);
        foreach (var node in nodes)
        {
            var slash = node.InstanceId.LastIndexOf('\\');
            if (slash < 0 || !node.InstanceId[(slash + 1)..].Equals(serial, StringComparison.OrdinalIgnoreCase)
                || node.InstanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase) || VendorIdOf(node.InstanceId) is not { } vid)
            {
                continue;
            }

            var product = CleanProduct(node.ReportedName, serial);
            var vendor = Vendors.TryGetValue(vid, out var known) ? known.Name : null;
            if (vid == GoogleVendorId && product?.StartsWith("Pixel", StringComparison.OrdinalIgnoreCase) != true
                && product?.StartsWith("Nexus", StringComparison.OrdinalIgnoreCase) != true)
            {
                vendor = null;
            }

            return (vendor, product);
        }

        return (null, null);
    }

    private const ushort GoogleVendorId = 0x18D1;

    // Strings that name no product: Android's defaults, interfaces, Qualcomm/MediaTek reference boards and chips.
    private static readonly string[] GenericProductWords =
        ["android", "composite", "mtp", "ptp", "adb", "hdk", "qrd", "evb", "reference", "kona", "lahaina", "taro", "kalama", "msm", "sdm", "mt6", "mt8"];

    private static string? CleanProduct(string? reported, string serial)
    {
        if (reported is null)
        {
            return null;
        }

        var words = reported.Replace('_', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !w.StartsWith("SN:", StringComparison.OrdinalIgnoreCase)
                        && !(serial.Length >= 4 && w.Contains(serial, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var product = string.Join(' ', words).Trim();
        return product.Length == 0 || GenericProductWords.Any(g => product.Contains(g, StringComparison.OrdinalIgnoreCase)) ? null : product;
    }

    /// <summary>Android devices whose driver is missing or broken, one entry per interface.</summary>
    public static IReadOnlyList<DriverIssue> Evaluate(IEnumerable<UsbDeviceNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var issues = new List<DriverIssue>();
        foreach (var node in nodes)
        {
            if (VendorIdOf(node.InstanceId) is not { } vid)
            {
                continue;
            }

            // An ADB interface is a phone whatever the vendor; other interfaces only for known Android makers.
            if (!Vendors.TryGetValue(vid, out var vendor))
            {
                if (!node.IsAdbInterface)
                {
                    continue;
                }

                vendor = UnknownVendor;
            }

            if (node.ProblemCode is not { } code)
            {
                if (node.IsAdbInterface && !node.HasAdbDeviceInterface)
                {
                    issues.Add(new DriverIssue(vendor.Name, vid, node.Description, DriverProblem.NotUsableByAdb, 0, vendor.Page, node.InstanceId));
                }

                continue;
            }

            // A node without a driver often has no description at all: still a phone candidate.
            if (vendor.OnlyPhones && !node.IsAdbInterface && node.Description is { Length: > 0 } description
                && !PhoneWords.Any(w => description.Contains(w, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var problem = code switch
            {
                1 or 28 => DriverProblem.MissingDriver,
                22 => DriverProblem.Disabled,
                _ => DriverProblem.Failed,
            };
            issues.Add(new DriverIssue(vendor.Name, vid, node.Description, problem, code, vendor.Page, node.InstanceId));
        }

        return issues;
    }
}
