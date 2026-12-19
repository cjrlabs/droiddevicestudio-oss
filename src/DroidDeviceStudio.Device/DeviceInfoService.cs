using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

public interface IDeviceInfoService
{
    /// <summary>Reads everything for the device page (≈ 10 shell requests, well under a second over USB).</summary>
    Task<DeviceDetails> GetAsync(string serial, CancellationToken cancellationToken);
}

/// <summary>What vendor providers get to work with: the raw outputs already read for the generic part.</summary>
public sealed record VendorContext(string Serial, IReadOnlyDictionary<string, string> Properties, string BatteryOutput);

/// <summary>Vendor-specific additions. The generic part always runs; providers only add or refine.</summary>
public interface IVendorDetailsProvider
{
    bool AppliesTo(DeviceIdentity identity);

    DeviceDetails Enrich(DeviceDetails details, VendorContext context);
}

public sealed class DeviceInfoService(IAdbShell shell, IMarketingNameCatalog names, IEnumerable<IVendorDetailsProvider> vendors) : IDeviceInfoService
{
    public async Task<DeviceDetails> GetAsync(string serial, CancellationToken cancellationToken)
    {
        var props = Getprop.Parse((await shell.RunAsync(serial, "getprop", cancellationToken).ConfigureAwait(false)).Output);

        // Only the lines we need: diskstats also lists every installed app.
        var battery = await TryRunAsync(serial, "dumpsys battery", cancellationToken).ConfigureAwait(false);
        var batterySysfs = await TryRunAsync(serial, Parsers.BatterySysfsCommand, cancellationToken).ConfigureAwait(false);
        var disk = await TryRunAsync(serial, "dumpsys diskstats | grep Data-Free", cancellationToken).ConfigureAwait(false);
        var memory = await TryRunAsync(serial, "grep MemTotal /proc/meminfo", cancellationToken).ConfigureAwait(false);
        var kernel = (await TryRunAsync(serial, "uname -r", cancellationToken).ConfigureAwait(false))?.Trim();
        var securityExtra = await TryRunAsync(serial, SecurityParsers.ExtraCommand, cancellationToken).ConfigureAwait(false);
        var accounts = await TryRunAsync(serial, SecurityParsers.AccountsCommand, cancellationToken).ConfigureAwait(false);
        var setup = await TryRunAsync(serial, SetupParsers.Command, cancellationToken).ConfigureAwait(false);

        var identity = new DeviceIdentity
        {
            Model = props.Value("ro.product.model"),
            Brand = props.Value("ro.product.brand"),
            Manufacturer = props.Value("ro.product.manufacturer"),
            CodeName = props.Value("ro.product.device"),
            Chip = Chips.Describe(props.Value("ro.soc.manufacturer"), props.Value("ro.soc.model")),
            SerialNumber = props.Value("ro.serialno") ?? props.Value("ro.boot.serialno") ?? serial,
            AndroidVersion = props.Value("ro.build.version.release"),
            Sdk = int.TryParse(props.Value("ro.build.version.sdk"), System.Globalization.CultureInfo.InvariantCulture, out var sdk) ? sdk : null,
            SecurityPatch = Parsers.ParseDate(props.Value("ro.build.version.security_patch")),
            BuildNumber = props.Value("ro.build.display.id"),
            Baseband = props.Value("gsm.version.baseband")?.Split(',')[0],
            Kernel = string.IsNullOrEmpty(kernel) ? null : kernel,
        };

        var marketName = props.Value("ro.product.marketname") ?? props.Value("ro.product.vendor.marketname");
        if (marketName is null)
        {
            await names.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            marketName = names.Find(identity.Model, identity.CodeName);
        }

        identity = identity with { MarketingName = marketName };

        var details = new DeviceDetails(
            identity,
            await ReadImeiAsync(serial, identity, cancellationToken).ConfigureAwait(false),
            disk is null ? null : Parsers.ParseDiskstats(disk),
            memory is null ? null : Parsers.ParseMeminfo(memory),
            battery is null ? null : Parsers.ApplyBatterySysfs(Parsers.ParseBattery(battery), batterySysfs ?? ""),
            Samsung: null,
            DateTimeOffset.Now,
            SecurityParsers.Parse(props, securityExtra ?? "", accounts),
            setup is null ? null : SetupParsers.Parse(setup));

        var context = new VendorContext(serial, props, battery ?? "");
        foreach (var vendor in vendors)
        {
            if (vendor.AppliesTo(identity))
            {
                details = vendor.Enrich(details, context);
            }
        }

        return details;
    }

    /// <summary>
    /// IPhoneSubInfo transaction codes change between Android versions and some return the IMSI. So the
    /// per-slot values (code 4) only count when an independent code agrees: code 1 returns the IMEI of the
    /// <b>default</b> slot (on the Z Flip4 that is slot 2), so it must equal one of them. That proves code 4
    /// means "IMEI per slot" on this device.
    /// </summary>
    private async Task<ImeiInfo> ReadImeiAsync(string serial, DeviceIdentity identity, CancellationToken cancellationToken)
    {
        var slot1 = await CallAsync("service call iphonesubinfo 4 i32 0 s16 com.android.shell").ConfigureAwait(false);
        var slot2 = await CallAsync("service call iphonesubinfo 4 i32 1 s16 com.android.shell").ConfigureAwait(false);
        var byDefault = await CallAsync("service call iphonesubinfo 1 s16 com.android.shell").ConfigureAwait(false);

        if (Parsers.IsValidImei(byDefault) && (byDefault == slot1 || byDefault == slot2))
        {
            var first = Parsers.IsValidImei(slot1) ? slot1 : null;
            var second = Parsers.IsValidImei(slot2) && slot2 != slot1 ? slot2 : null;
            return first is null ? new ImeiInfo(second, null, null) : new ImeiInfo(first, second, null);
        }

        return ImeiInfo.Unavailable(identity.Baseband is null ? ImeiUnavailableReason.NoTelephony : ImeiUnavailableReason.NotPermitted);

        async Task<string?> CallAsync(string command)
        {
            var output = await TryRunAsync(serial, command, cancellationToken).ConfigureAwait(false);
            return output is null ? null : Parsers.DecodeParcelString(output);
        }
    }

    /// <summary>A single failing command must not cost the whole page; the command log keeps the error.</summary>
    private async Task<string?> TryRunAsync(string serial, string command, CancellationToken cancellationToken)
    {
        try
        {
            return (await shell.RunAsync(serial, command, cancellationToken).ConfigureAwait(false)).Output;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>Samsung: product code (color, CSC), date from the serial number.</summary>
public sealed class SamsungDetailsProvider : IVendorDetailsProvider
{
    public bool AppliesTo(DeviceIdentity identity) => Samsung.IsSamsung(identity.Brand, identity.Manufacturer);

    public DeviceDetails Enrich(DeviceDetails details, VendorContext context)
    {
        var props = context.Properties;
        var samsung = Samsung.Decode(
            props.Value("ril.product_code"),
            details.Identity.Model,
            props.Value("ro.csc.sales_code") ?? props.Value("ro.boot.sales_code"),
            details.Identity.SerialNumber);
        return details with { Samsung = samsung };
    }
}
