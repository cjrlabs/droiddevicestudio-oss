namespace DroidDeviceStudio.Core.Devices;

/// <summary>Everything the device page shows. Sections are null when the device didn't provide them.</summary>
public sealed record DeviceDetails(
    DeviceIdentity Identity,
    ImeiInfo Imei,
    StorageInfo? Storage,
    MemoryInfo? Memory,
    BatteryInfo? Battery,
    SamsungInfo? Samsung,
    DateTimeOffset ReadAt,
    SecurityInfo? Security = null,
    SetupInfo? Setup = null);

public sealed record DeviceIdentity
{
    /// <summary>"Galaxy Z Flip4". From the device (Xiaomi …) or Google's device list; null if unknown.</summary>
    public string? MarketingName { get; init; }

    public string? Model { get; init; }

    public string? Brand { get; init; }

    public string? Manufacturer { get; init; }

    public string? CodeName { get; init; }

    /// <summary>The processor, e.g. "Qualcomm Snapdragon 8+ Gen 1 (SM8475)" (Android 12+).</summary>
    public string? Chip { get; init; }

    /// <summary>Personal data: show, never log.</summary>
    public string? SerialNumber { get; init; }

    public string? AndroidVersion { get; init; }

    public int? Sdk { get; init; }

    public DateOnly? SecurityPatch { get; init; }

    /// <summary>ro.build.display.id, e.g. "BP2A.250605.031.A3.F721BXXSCIZH3".</summary>
    public string? BuildNumber { get; init; }

    public string? Baseband { get; init; }

    public string? Kernel { get; init; }
}

public enum ImeiUnavailableReason
{
    /// <summary>No mobile network hardware (Wi-Fi tablet).</summary>
    NoTelephony,

    /// <summary>Android refused the request (newer versions or some vendors).</summary>
    NotPermitted,
}

/// <summary>Only Luhn-checked values end up here (an IMSI must never be shown as an IMEI).</summary>
public sealed record ImeiInfo(string? Imei1, string? Imei2, ImeiUnavailableReason? UnavailableReason)
{
    public static ImeiInfo Unavailable(ImeiUnavailableReason reason) => new(null, null, reason);
}

public sealed record StorageInfo(long TotalBytes, long FreeBytes, int? NominalGigabytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;
}

public sealed record MemoryInfo(long TotalBytes, int? NominalGigabytes);

public enum BatteryStatus
{
    Unknown,
    Charging,
    Discharging,
    NotCharging,
    Full,
}

public enum BatteryHealth
{
    Unknown,
    Good,
    Overheat,
    Dead,
    OverVoltage,
    Failure,
    Cold,
}

public sealed record BatteryInfo
{
    public int? LevelPercent { get; init; }

    public BatteryStatus Status { get; init; }

    /// <summary>The coarse condition every Android reports.</summary>
    public BatteryHealth Health { get; init; }

    /// <summary>Remaining capacity in percent where available (Samsung ASOC, else kernel charge_full / charge_full_design). An estimate.</summary>
    public int? HealthPercent { get; init; }

    public double? TemperatureCelsius { get; init; }

    public int? VoltageMillivolts { get; init; }

    public string? Technology { get; init; }

    /// <summary>"USB", "AC", "Wireless", null when not plugged in.</summary>
    public string? PowerSource { get; init; }

    public int? CycleCount { get; init; }

    /// <summary>Samsung: the day the battery was first used (anchor for warranty estimates).</summary>
    public DateOnly? FirstUseDate { get; init; }
}

public sealed record SamsungInfo
{
    /// <summary>ril.product_code, e.g. "SM-F721BZAGEUX".</summary>
    public string? ProductCode { get; init; }

    /// <summary>"ZA". Color codes are only unique per model series.</summary>
    public string? ColorCode { get; init; }

    /// <summary>Only when the code is confirmed for this model series; else null.</summary>
    public string? ColorName { get; init; }

    /// <summary>CSC, e.g. "EUX".</summary>
    public string? SalesCode { get; init; }

    /// <summary>ISO 3166 code, or "EU" for pan-European CSCs; null if unknown.</summary>
    public string? SalesRegion { get; init; }

    /// <summary>From the serial number (year + month). An estimate: first day of that month.</summary>
    public DateOnly? ManufacturedEstimate { get; init; }
}
