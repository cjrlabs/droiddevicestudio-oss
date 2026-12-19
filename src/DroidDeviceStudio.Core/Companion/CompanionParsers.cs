using System.Globalization;
using System.Text.Json;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Location;

namespace DroidDeviceStudio.Core.Companion;

/// <summary>What the companion reports about itself (provider path <c>info</c>).</summary>
public sealed record CompanionInfo(int Protocol, long VersionCode, int Sdk);

/// <summary>One app as the companion sees it: label in the device language, optional icon (PNG).</summary>
public sealed record CompanionApp(string PackageName, string Label, byte[]? IconPng);

/// <summary>
/// Parsers for <c>adb shell content query --uri content://com.cjrlabs.dds.companion/…</c>. The provider puts one
/// compact JSON object per row into a single column, so every line reads <c>Row: N json={…}</c>.
/// Pure functions; malformed rows are skipped.
/// </summary>
public static class CompanionParsers
{
    public const string PackageName = "com.cjrlabs.dds.companion";

    /// <summary>The protocol this PC side speaks. A companion with another one gets reinstalled.</summary>
    public const int Protocol = 1;

    public static string QueryCommand(string path) => $"content query --uri 'content://{PackageName}/{path}'";

    /// <summary>
    /// The shell has no <c>content</c> command (AYN Thor: removed from the system). Then the companion answers through
    /// <see cref="BroadcastQueryCommand"/> instead.
    /// </summary>
    public static bool IsContentMissing(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Contains("content: inaccessible or not found", StringComparison.Ordinal)
               || output.Contains("content: not found", StringComparison.Ordinal);
    }

    /// <summary>Where the companion's ShellReceiver puts its answers (Android/data is private to it and the shell).</summary>
    public const string ShellFolder = "/sdcard/Android/data/" + PackageName + "/files";

    /// <summary>
    /// The query done by the companion itself (ShellReceiver.kt), for systems without <c>content</c>. Prints the same as
    /// <c>content query</c>; the answer file is deleted in the same call. <paramref name="uri"/> is a full content URI.
    /// </summary>
    public static string BroadcastQueryCommand(string uri, string? projection = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var id = Guid.NewGuid().ToString("N");
        var extra = projection is null ? "" : $" --es projection '{projection}'";
        return Broadcast($"--es op query --es uri '{uri}'{extra}", id);
    }

    /// <summary>Moves <c>ShellFolder/in/name</c> into the companion's vCard import folder; prints "dds-ok".</summary>
    public static string BroadcastImportCommand(string name) => Broadcast($"--es op import --es name '{name}'", Guid.NewGuid().ToString("N"));

    // -f 32: FLAG_INCLUDE_STOPPED_PACKAGES, the companion may never have been started.
    private static string Broadcast(string extras, string id)
        => $"f={ShellFolder}/out/{id}.txt; am broadcast -f 32 -n {PackageName}/.ShellReceiver {extras} --es id {id} >/dev/null 2>&1; cat $f 2>/dev/null; rm -f $f";

    /// <summary>The JSON objects of all rows, in order.</summary>
    public static IEnumerable<JsonElement> ReadRows(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var start = line.StartsWith("Row: ", StringComparison.Ordinal) ? line.IndexOf(" json=", StringComparison.Ordinal) : -1;
            if (start < 0)
            {
                continue;
            }

            JsonElement row;
            try
            {
                using var doc = JsonDocument.Parse(line.AsMemory(start + 6));
                row = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }

            if (row.ValueKind == JsonValueKind.Object)
            {
                yield return row;
            }
        }
    }

    public static CompanionInfo? ParseInfo(string output)
    {
        var row = ReadRows(output).FirstOrDefault();
        return row.ValueKind == JsonValueKind.Object
               && row.TryGetProperty("protocol", out var protocol) && protocol.TryGetInt32(out var p)
               && row.TryGetProperty("versionCode", out var version) && version.TryGetInt64(out var v)
            ? new CompanionInfo(p, v, row.TryGetProperty("sdk", out var sdk) && sdk.TryGetInt32(out var s) ? s : 0)
            : null;
    }

    /// <summary><c>content call</c> of a companion method (see CompanionProvider.call).</summary>
    /// <summary>The erase helper (companion/wipe): its own small APK, installed only to erase a phone.</summary>
    public const string WipePackageName = "com.cjrlabs.dds.wipe";

    public static string CallCommand(string method, string? arg = null, string authority = PackageName)
        => $"content call --uri 'content://{authority}' --method '{method}'" + (arg is null ? "" : $" --arg '{arg}'");

    /// <summary><c>content call</c> answers "Result: Bundle[{json={...}}]"; null without a JSON answer (error, old companion).</summary>
    public static JsonElement? ReadCallResult(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var start = output.IndexOf("json=", StringComparison.Ordinal);
        var end = output.LastIndexOf("}]", StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(output[(start + 5)..end]);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The companion's answer to <c>wipe</c>.</summary>
    public static WipeOutcome ParseWipe(string output)
    {
        if (ReadCallResult(output) is not { } json)
        {
            return WipeOutcome.Failed;
        }

        if (json.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            return WipeOutcome.Started;
        }

        return json.TryGetProperty("error", out var error) && error.GetString() is "not_allowed" or "not_admin"
            ? WipeOutcome.NotAllowed
            : WipeOutcome.Failed;
    }

    /// <summary><c>location</c>: {"active":true,"lat":…,"lon":…} or {"active":false,"error":"not_allowed"}.</summary>
    public static MockLocationState ParseLocation(string output)
    {
        var row = ReadRows(output).FirstOrDefault();
        if (row.ValueKind != JsonValueKind.Object)
        {
            return MockLocationState.Off with { Error = MockLocationError.Failed };
        }

        if (row.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.True
            && row.TryGetProperty("lat", out var lat) && lat.TryGetDouble(out var latitude)
            && row.TryGetProperty("lon", out var lon) && lon.TryGetDouble(out var longitude))
        {
            return new MockLocationState(true, new GeoPoint(latitude, longitude), MockLocationError.None);
        }

        var error = row.TryGetProperty("error", out var e) ? e.GetString() switch
        {
            null => MockLocationError.None,
            "not_allowed" => MockLocationError.NotAllowed,
            _ => MockLocationError.Failed,
        } : MockLocationError.None;
        return MockLocationState.Off with { Error = error };
    }

    /// <summary><c>apps</c> or <c>apps/icons</c>. Rows without package or with a broken icon keep what is valid.</summary>
    public static IReadOnlyList<CompanionApp> ParseApps(string output)
    {
        var apps = new List<CompanionApp>();
        foreach (var row in ReadRows(output))
        {
            if (!row.TryGetProperty("p", out var p) || p.GetString() is not { Length: > 0 } package)
            {
                continue;
            }

            var label = row.TryGetProperty("l", out var l) && l.GetString() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : package;
            byte[]? icon = null;
            if (row.TryGetProperty("i", out var i) && i.GetString() is { Length: > 0 } base64)
            {
                try
                {
                    icon = Convert.FromBase64String(base64);
                }
                catch (FormatException)
                {
                }
            }

            apps.Add(new CompanionApp(package, label, icon));
        }

        return apps;
    }

    /// <summary><c>media/thumbs</c>: MediaStore id → JPEG bytes. Rows without id or with broken data are skipped.</summary>
    public static IReadOnlyDictionary<long, byte[]> ParseThumbnails(string output)
    {
        var thumbnails = new Dictionary<long, byte[]>();
        foreach (var row in ReadRows(output))
        {
            if (row.TryGetProperty("id", out var id) && id.TryGetInt64(out var key)
                && row.TryGetProperty("t", out var t) && t.GetString() is { Length: > 0 } base64)
            {
                try
                {
                    thumbnails[key] = Convert.FromBase64String(base64);
                }
                catch (FormatException)
                {
                }
            }
        }

        return thumbnails;
    }

    /// <summary>
    /// <c>pm list packages --show-versioncode com.cjrlabs.dds.companion</c> → the installed versionCode, null if not
    /// installed. pm filters by substring, so the exact name is checked.
    /// </summary>
    public static long? ParseInstalledVersion(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var prefix = $"package:{PackageName} versionCode:";
            if (line.StartsWith(prefix, StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
            {
                return version;
            }
        }

        return null;
    }
}
