using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Adb.Management;

/// <summary>
/// Devices in bootloader mode are invisible to adb. fastboot has no event stream, so this polls
/// <c>fastboot devices</c> and reports the list whenever it changes.
/// </summary>
internal sealed class FastbootDeviceSource(IAdbHost host, ICommandRunner runner, TimeProvider time) : IDeviceSource
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private IReadOnlyList<SeenDevice>? _last;

    public event Action<SourceUpdate>? Updated;

    public void Start() => _ = PollAsync();

    private async Task PollAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var result = await runner.RunAsync(
                        new CommandRequest(host.Tools.FastbootPath, ["devices"], Timeout: TimeSpan.FromSeconds(5), Quiet: true),
                        _stop.Token).ConfigureAwait(false);
                    var devices = Parse(result.Output);
                    if (_last is null || !_last.SequenceEqual(devices))
                    {
                        _last = devices;
                        Updated?.Invoke(new SourceUpdate(DeviceSourceKind.Fastboot, devices));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // fastboot missing or hanging: keep the last list, try again next round.
                }

                await Task.Delay(PollInterval, time, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Lines look like <c>SERIAL\tfastboot</c> (fastbootd: <c>SERIAL\tfastbootd</c>).</summary>
    internal static IReadOnlyList<SeenDevice> Parse(string output)
        => [.. output.Split('\n')
            .Select(line => line.Trim().Split('\t', ' '))
            .Where(parts => parts.Length >= 2 && parts[0].Length > 0 && parts[^1].StartsWith("fastboot", StringComparison.Ordinal))
            .Select(parts => new SeenDevice(parts[0], DeviceState.Fastboot))];

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
