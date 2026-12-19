using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Diagnostics;
using DroidDeviceStudio.Core.Privacy;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Device;

/// <summary>
/// Keeps the device's problems on the PC (Android drops them after about three days), so the overview can cover a month.
/// One file per device under the app data, named by the device key; nothing leaves the PC.
/// </summary>
public interface ICrashHistoryService
{
    /// <summary>Reads the DropBox, adds new problems to the history and saves it.</summary>
    Task<CrashHistory> UpdateAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Forgets what the PC collected for this device (the DropBox on the phone stays).</summary>
    Task ClearAsync(string serial, CancellationToken cancellationToken);
}

public sealed class CrashHistoryService(IDiagnosticsService diagnostics, IDeviceKeyResolver keys, TimeProvider time, string directory, ILogger<CrashHistoryService> logger)
    : ICrashHistoryService
{
    /// <summary>Reading one report takes a moment; a device with hundreds of crashes is read over several connects.</summary>
    private const int MaxReadsPerUpdate = 40;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public async Task<CrashHistory> UpdateAsync(string serial, CancellationToken cancellationToken)
    {
        var key = await keys.GetAsync(serial, cancellationToken).ConfigureAwait(false);
        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var history = Load(key);
            var reports = await diagnostics.GetCrashReportsAsync(serial, cancellationToken).ConfigureAwait(false);
            var added = new List<CrashRecord>();
            var reads = 0;
            var cutoff = time.GetLocalNow().DateTime - CrashHistory.KeepFor;
            foreach (var report in reports.Where(r => r.Kind != CrashKind.SystemLog && r.Time >= cutoff))
            {
                if (history.Records.Any(r => r.IsSameEntry(report)))
                {
                    continue;
                }

                CrashSummary? summary = null;
                if (reads++ < MaxReadsPerUpdate)
                {
                    var content = await diagnostics.GetCrashReportAsync(serial, report, cancellationToken).ConfigureAwait(false);
                    summary = content is null ? null : DropBox.Summarize(report.Kind, content);
                }
                else
                {
                    // Read next time; without content the cause would stay unknown for good.
                    continue;
                }

                added.Add(CrashRecord.From(report, summary));
            }

            var oldest = reports.Count > 0 ? reports.Min(r => r.Time) : (DateTime?)null;
            var merged = history.Merge(added, oldest, time.GetLocalNow().DateTime);
            Save(key, merged);
            return merged;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ClearAsync(string serial, CancellationToken cancellationToken)
    {
        var key = await keys.GetAsync(serial, cancellationToken).ConfigureAwait(false);
        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            File.Delete(PathOf(key));
        }
        finally
        {
            gate.Release();
        }
    }

    private string PathOf(string key) => Path.Combine(directory, key + ".json");

    private CrashHistory Load(string key)
    {
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            return CrashHistory.Empty;
        }

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, CrashHistoryJsonContext.Default.CrashHistory) ?? CrashHistory.Empty;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A damaged file only costs the history; the DropBox still has the last days.
            logger.LogWarning(ex, "Crash history {Key} unreadable, starting over", key);
            return CrashHistory.Empty;
        }
    }

    private void Save(string key, CrashHistory history)
    {
        Directory.CreateDirectory(directory);
        var path = PathOf(key);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, history, CrashHistoryJsonContext.Default.CrashHistory);
        }

        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CrashHistory))]
internal sealed partial class CrashHistoryJsonContext : JsonSerializerContext;

/// <summary>
/// Collects in the background: each device that becomes ready is read once per connection, so the history grows
/// without the crash page ever being opened.
/// </summary>
public sealed class CrashHistoryCollector(IDeviceManager devices, ICrashHistoryService history, IDeviceKeyResolver keys, ILogger<CrashHistoryCollector> logger)
    : IDisposable
{
    /// <summary>Right after connecting, the device page reads a lot; the history can wait.</summary>
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, byte> _done = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    private int _started;

    /// <summary>Safe to call again (setup retries after a failed download).</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            devices.DeviceChanged += OnDeviceChanged;
        }
    }

    private void OnDeviceChanged(object? sender, DeviceChangedEventArgs e)
    {
        var serial = e.Device.Serial;
        if (e.Kind == DeviceChangeKind.Removed)
        {
            _done.TryRemove(serial, out _);
            keys.Forget(serial);
            return;
        }

        if (e.Device.IsReady && _done.TryAdd(serial, 0))
        {
            _ = CollectAsync(serial);
        }
    }

    private async Task CollectAsync(string serial)
    {
        try
        {
            await Task.Delay(Delay, _stop.Token).ConfigureAwait(false);
            var result = await history.UpdateAsync(serial, _stop.Token).ConfigureAwait(false);
            if (logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
            {
                logger.LogInformation("Crash history of {Serial}: {Count} problem(s) kept", Redact.Serial(serial), result.Records.Count);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // Background work: a failure only means no new entries this time.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _done.TryRemove(serial, out _);
            logger.LogWarning(ex, "Collecting the crash history of {Serial} failed", Redact.Serial(serial));
        }
    }

    public void Dispose()
    {
        devices.DeviceChanged -= OnDeviceChanged;
        _stop.Cancel();
        _stop.Dispose();
    }
}
