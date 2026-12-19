using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Device;

public interface IDeviceDumpService
{
    /// <summary>All properties, settings, features and hardware details the shell can read (about 2 000 entries).</summary>
    Task<IReadOnlyList<DumpEntry>> GetDumpAsync(string serial, CancellationToken cancellationToken);
}

public sealed class DeviceDumpService(IAdbShell shell) : IDeviceDumpService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    public async Task<IReadOnlyList<DumpEntry>> GetDumpAsync(string serial, CancellationToken cancellationToken)
    {
        var output = (await shell.RunAsync(serial, DeviceDumpParsers.Command, cancellationToken, Timeout).ConfigureAwait(false)).Output;
        var entries = DeviceDumpParsers.Parse(output);
        return entries.Count > 0 ? entries : throw new InvalidOperationException("The device returned no properties.");
    }
}
