using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

/// <param name="Live">dumpsys battery merged with the kernel values (health %, cycles), plus current and charger.</param>
/// <param name="FullMah">What the battery holds today, if the kernel says (Pixel); else the statistics' estimate.</param>
/// <param name="DesignMah">What it held when new; only from the kernel.</param>
/// <param name="Usage">Null when the battery statistics can't be read.</param>
public sealed record BatteryReport(
    BatteryLive Live, int? FullMah, int? DesignMah, BatteryVerdict Verdict, BatteryUsage? Usage,
    IReadOnlyDictionary<int, IReadOnlyList<string>> PackagesByUid)
{
    public BatteryInfo Battery => Live.Battery;
}

public interface IBatteryReportService
{
    /// <summary>Level, current, voltage, temperature: one short shell call, fine to repeat every few seconds.</summary>
    Task<BatteryLive> GetLiveAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Everything for the report, including the usage since the last full charge.</summary>
    Task<BatteryReport> GetReportAsync(string serial, CancellationToken cancellationToken);
}

public sealed class BatteryReportService(IAdbShell shell) : IBatteryReportService
{
    private const string Separator = "---dds-sysfs---";
    private static readonly TimeSpan UsageTimeout = TimeSpan.FromMinutes(1);

    public async Task<BatteryLive> GetLiveAsync(string serial, CancellationToken cancellationToken)
        => (await ReadLiveAsync(serial, cancellationToken).ConfigureAwait(false)).Live;

    public async Task<BatteryReport> GetReportAsync(string serial, CancellationToken cancellationToken)
    {
        var (live, sysfs) = await ReadLiveAsync(serial, cancellationToken).ConfigureAwait(false);

        BatteryUsage? usage = null;
        try
        {
            var output = (await shell.RunAsync(serial, BatteryReportParsers.UsageCommand, cancellationToken, UsageTimeout).ConfigureAwait(false)).Output;
            usage = BatteryReportParsers.ParseUsage(output);
            if (usage.OnBattery is null && usage.Apps.Count == 0)
            {
                usage = null; // "Permission Denial" or an unknown format
            }
        }
        catch (TimeoutException)
        {
        }

        var uids = BatteryReportParsers.ParsePackageUids((await shell.RunAsync(serial, BatteryReportParsers.PackageUidsCommand, cancellationToken).ConfigureAwait(false)).Output);
        var full = sysfs.FullMah ?? usage?.LearnedCapacityMah ?? usage?.EstimatedCapacityMah;
        var verdict = BatteryReportParsers.Verdict(live.Battery.Health, live.Battery.HealthPercent);
        return new BatteryReport(live, full, sysfs.DesignMah, verdict, usage, uids);
    }

    private async Task<(BatteryLive Live, BatterySysfs Sysfs)> ReadLiveAsync(string serial, CancellationToken cancellationToken)
    {
        var output = (await shell.RunAsync(serial, $"dumpsys battery; echo {Separator}; {BatteryReportParsers.SysfsCommand}", cancellationToken).ConfigureAwait(false)).Output;
        var split = output.IndexOf(Separator, StringComparison.Ordinal);
        var dumpsys = split >= 0 ? output[..split] : output;
        var kernel = split >= 0 ? output[(split + Separator.Length)..] : "";
        var battery = Parsers.ApplyBatterySysfs(Parsers.ParseBattery(dumpsys), kernel);
        var sysfs = BatteryReportParsers.ParseSysfs(kernel);
        return (new BatteryLive(battery, sysfs.CurrentMilliamps ?? BatteryReportParsers.DumpsysCurrent(dumpsys), BatteryReportParsers.ChargerWatts(dumpsys)), sysfs);
    }
}
