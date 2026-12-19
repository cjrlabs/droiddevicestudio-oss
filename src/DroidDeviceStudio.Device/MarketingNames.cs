using System.Text;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Device;

/// <summary>Model → marketing name ("SM-F721B" → "Galaxy Z Flip4").</summary>
public interface IMarketingNameCatalog
{
    /// <summary>From the cached list; null when unknown or the list isn't there yet.</summary>
    string? Find(string? model, string? codeName);

    /// <summary>Loads the cached list, downloading it first when missing or older than <see cref="MarketingNameCatalog.MaxAge"/>.</summary>
    Task EnsureLoadedAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Google Play's public "supported devices" list, fetched from Google at runtime and cached in the app
/// data (we don't redistribute it). Without network the cached copy keeps working; without any copy
/// the app shows the model number instead.
/// </summary>
public sealed partial class MarketingNameCatalog(string dataDirectory, HttpClient http, ILogger<MarketingNameCatalog> logger) : IMarketingNameCatalog, IDisposable
{
    public static readonly Uri Source = new("https://storage.googleapis.com/play_public/supported_devices.csv");
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path = Path.Combine(dataDirectory, "catalog", "supported_devices.csv");
    private volatile Dictionary<string, List<Entry>>? _byModel;

    public string? Find(string? model, string? codeName)
    {
        if (string.IsNullOrWhiteSpace(model) || _byModel is not { } index || !index.TryGetValue(model.Trim(), out var entries))
        {
            return null;
        }

        var match = entries.FirstOrDefault(e => string.Equals(e.Device, codeName, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return match.Name;
        }

        // Without a code name match, only answer when all entries agree.
        var names = entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).ToList();
        return names.Count == 1 ? names[0] : null;
    }

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var file = new FileInfo(_path);
            if (!file.Exists || DateTime.UtcNow - file.LastWriteTimeUtc > MaxAge)
            {
                try
                {
                    await DownloadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Offline or blocked: use the old copy if there is one.
                    LogDownloadFailed(logger, ex.GetType().Name);
                }
            }

            if (_byModel is null && File.Exists(_path))
            {
                _byModel = Parse(await File.ReadAllTextAsync(_path, Encoding.Unicode, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DownloadAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".download";
        using (var response = await http.GetAsync(Source, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var target = File.Create(temp);
            await response.Content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }

        // Sanity check before replacing a working copy: it must parse into a real list.
        var parsed = Parse(await File.ReadAllTextAsync(temp, Encoding.Unicode, cancellationToken).ConfigureAwait(false));
        if (parsed.Count < 1000)
        {
            File.Delete(temp);
            throw new IOException($"The device list has only {parsed.Count} models.");
        }

        File.Move(temp, _path, overwrite: true);
        _byModel = parsed;
        LogDownloaded(logger, parsed.Count);
    }

    /// <summary>CSV (UTF-16): Retail Branding, Marketing Name, Device, Model. Fields may be quoted.</summary>
    internal static Dictionary<string, List<Entry>> Parse(string csv)
    {
        var index = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        var first = true;
        foreach (var line in csv.Split('\n'))
        {
            if (first)
            {
                first = false;
                continue;
            }

            var fields = SplitCsv(line.TrimEnd('\r'));
            if (fields.Count < 4 || fields[1].Length == 0 || fields[3].Length == 0)
            {
                continue;
            }

            var entry = new Entry(fields[0], fields[1], fields[2]);
            if (!index.TryGetValue(fields[3], out var list))
            {
                index[fields[3]] = list = [];
            }

            list.Add(entry);
        }

        return index;
    }

    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>(4);
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                fields.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString().Trim());
        return fields;
    }

    /// <summary>Tests: use this list instead of the cached file.</summary>
    internal void Load(string csv) => _byModel = Parse(csv);

    public void Dispose() => _gate.Dispose();

    internal sealed record Entry(string Brand, string Name, string Device);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device list downloaded ({Count} models)")]
    private static partial void LogDownloaded(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Device list download failed: {ErrorType}")]
    private static partial void LogDownloadFailed(ILogger logger, string errorType);
}
