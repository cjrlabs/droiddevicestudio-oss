using System.Globalization;
using System.Text;
using DroidDeviceStudio.Core.Files;

namespace DroidDeviceStudio.Core.Settings;

public enum SettingKind
{
    /// <summary>A value from <c>settings get</c>, put back with <c>settings put</c>.</summary>
    Value,

    /// <summary>A volume stream (<c>cmd media_session volume</c>); scaled when the range differs.</summary>
    Volume,

    /// <summary>A ringtone setting: saved by the tone's title, found again by title on the target device.</summary>
    Tone,
}

/// <summary>One setting the backup takes along. <paramref name="Id"/> is stable (stored in backups, used for labels).</summary>
/// <param name="OnlyIfSet">Applied only where the device already has a value (a second SIM's ringtone exists on dual-SIM phones only).</param>
public sealed record SettingDefinition(string Id, SettingKind Kind, string Namespace, string Key, int Stream = 0, bool OnlyIfSet = false)
{
    /// <summary>Whether <paramref name="raw"/> (from <c>settings get</c>) means the device has no such setting.</summary>
    public bool IsMissing(string? raw) => raw is null || (raw == "null" && (Kind == SettingKind.Value || OnlyIfSet));
}

/// <summary>A saved setting. Tones: <paramref name="Value"/> is the title, <paramref name="ToneVolume"/> "internal" or "external" (silent tones aren't saved).</summary>
public sealed record SavedSetting(string Id, string Value, int? Max = null, string? ToneVolume = null);

/// <summary>A saved Wi-Fi network: only name and kind; Android never hands out the password.</summary>
public sealed record WifiNetwork(string Ssid, string Security);

/// <summary>What the backup keeps of the phone's settings (settings.json in a snapshot).</summary>
public sealed class DeviceSettingsData
{
    public List<SavedSetting> Settings { get; set; } = [];

    public List<WifiNetwork> Wifi { get; set; } = [];
}

/// <summary>
/// The settings people actually miss on a new or reset phone. A fixed list on purpose: most of the ~1 250 values
/// are device-specific (ids, calibration, vendor switches) and would do harm on another phone.
/// </summary>
public static class SettingsCatalog
{
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        new("ringtone", SettingKind.Tone, "system", "ringtone"),
        new("ringtone2", SettingKind.Tone, "system", "ringtone_2", OnlyIfSet: true),
        new("notification", SettingKind.Tone, "system", "notification_sound"),
        new("alarm", SettingKind.Tone, "system", "alarm_alert"),
        new("volumeRing", SettingKind.Volume, "", "", 2),
        new("volumeMedia", SettingKind.Volume, "", "", 3),
        new("volumeAlarm", SettingKind.Volume, "", "", 4),
        new("volumeNotification", SettingKind.Volume, "", "", 5),
        new("vibrateWhenRinging", SettingKind.Value, "system", "vibrate_when_ringing"),
        new("haptic", SettingKind.Value, "system", "haptic_feedback_enabled"),
        new("touchSounds", SettingKind.Value, "system", "sound_effects_enabled"),
        new("dialpadTones", SettingKind.Value, "system", "dtmf_tone"),
        new("lockSounds", SettingKind.Value, "system", "lockscreen_sounds_enabled"),
        new("screenTimeout", SettingKind.Value, "system", "screen_off_timeout"),
        new("autoBrightness", SettingKind.Value, "system", "screen_brightness_mode"),
        new("autoRotate", SettingKind.Value, "system", "accelerometer_rotation"),
        new("fontScale", SettingKind.Value, "system", "font_scale"),
        new("timeFormat", SettingKind.Value, "system", "time_12_24"),
        new("autoTime", SettingKind.Value, "global", "auto_time"),
        new("autoTimeZone", SettingKind.Value, "global", "auto_time_zone"),
    ];

    public static SettingDefinition? Find(string id) => All.FirstOrDefault(d => d.Id == id);
}

public static class SettingsParsers
{
    private const string WifiMarker = "dds-wifi";

    /// <summary>One shell call: every value as "id=value", every volume as "id=&lt;cmd output&gt;", then the Wi-Fi list.</summary>
    public static string ReadCommand()
    {
        var sb = new StringBuilder();
        foreach (var d in SettingsCatalog.All)
        {
            sb.Append(d.Kind == SettingKind.Volume
                ? $"echo \"{d.Id}=$(cmd media_session volume --stream {d.Stream.ToString(CultureInfo.InvariantCulture)} --get 2>/dev/null | tail -n 1)\"; "
                : $"echo \"{d.Id}=$(settings get {d.Namespace} {d.Key})\"; ");
        }

        sb.Append($"echo {WifiMarker}; cmd wifi list-networks 2>/dev/null");
        return sb.ToString();
    }

    /// <summary>Raw values by setting id (only ids of the catalog; "null" = not set on this device) and the Wi-Fi list.</summary>
    public static (IReadOnlyDictionary<string, string> Values, IReadOnlyList<WifiNetwork> Wifi) ParseRead(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var wifiLines = new List<string>();
        var inWifi = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line == WifiMarker)
            {
                inWifi = true;
            }
            else if (inWifi)
            {
                wifiLines.Add(line);
            }
            else if (line.IndexOf('=', StringComparison.Ordinal) is > 0 and var eq && SettingsCatalog.Find(line[..eq]) is not null)
            {
                values[line[..eq]] = line[(eq + 1)..].Trim();
            }
        }

        return (values, ParseWifi(wifiLines));
    }

    /// <summary>The settings to save, from raw values; unset ones and unreadable volumes are left out.</summary>
    public static List<SavedSetting> ToSaved(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var saved = new List<SavedSetting>();
        foreach (var d in SettingsCatalog.All)
        {
            if (!values.TryGetValue(d.Id, out var raw))
            {
                continue;
            }

            switch (d.Kind)
            {
                case SettingKind.Volume when ParseVolume(raw) is var (level, _, max):
                    saved.Add(new SavedSetting(d.Id, level.ToString(CultureInfo.InvariantCulture), max));
                    break;
                case SettingKind.Tone when ParseTone(raw) is var (volume, _, title) && title is not null:
                    saved.Add(new SavedSetting(d.Id, title, ToneVolume: volume));
                    break;
                case SettingKind.Value when raw.Length > 0 && raw != "null":
                    saved.Add(new SavedSetting(d.Id, raw));
                    break;
            }
        }

        return saved;
    }

    /// <summary>"[V] volume is 11 in range [0..15]" → (11, 0, 15).</summary>
    public static (int Level, int Min, int Max)? ParseVolume(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var match = System.Text.RegularExpressions.Regex.Match(output, @"volume is (\d+) in range \[(\d+)\.\.(\d+)\]");
        return match.Success
            ? (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>
    /// "content://media/internal/audio/media/99?title=Asteroid&amp;canonical=1" → ("internal", 99, "Asteroid").
    /// The title is null when the URI doesn't carry it (then it has to be looked up).
    /// </summary>
    public static (string Volume, long Id, string? Title)? ParseTone(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var match = System.Text.RegularExpressions.Regex.Match(uri, @"^content://media/(internal|external(?:_primary)?)/audio/media/(\d+)(?:\?(.*))?$");
        if (!match.Success)
        {
            return null;
        }

        string? title = null;
        foreach (var pair in match.Groups[3].Value.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.StartsWith("title=", StringComparison.Ordinal))
            {
                title = Uri.UnescapeDataString(pair[6..].Replace('+', ' '));
            }
        }

        var volume = match.Groups[1].Value.StartsWith("external", StringComparison.Ordinal) ? "external" : "internal";
        return (volume, long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), title);
    }

    /// <summary>
    /// <c>cmd wifi list-networks</c>: "Network Id  SSID  Security type" and one line per network. The SSID may contain
    /// spaces; the id is the first word and the security type the last. A network in WPA2/WPA3 transition mode is
    /// listed once per type (Z Flip4): it is kept once.
    /// </summary>
    public static IReadOnlyList<WifiNetwork> ParseWifi(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var networks = new List<WifiNetwork>();
        foreach (var line in lines.Select(l => l.Trim()))
        {
            var first = line.IndexOf(' ', StringComparison.Ordinal);
            var last = line.LastIndexOf(' ');
            if (first <= 0 || last <= first || !line[..first].All(char.IsAsciiDigit))
            {
                continue;
            }

            var ssid = line[first..last].Trim();
            if (ssid.Length > 0 && !networks.Any(n => n.Ssid == ssid))
            {
                networks.Add(new WifiNetwork(ssid, line[(last + 1)..]));
            }
        }

        return networks;
    }

    /// <summary>A volume level for another range: same share of the maximum, rounded, kept inside the range.</summary>
    public static int ScaleVolume(int level, int savedMax, int min, int max)
    {
        if (savedMax <= 0 || max <= 0)
        {
            return Math.Clamp(level, min, Math.Max(min, max));
        }

        var scaled = (int)Math.Round((double)level * max / savedMax, MidpointRounding.AwayFromZero);
        return Math.Clamp(scaled, min, max);
    }

    /// <summary>Lists the tones of one media volume: "_id|title" per row.</summary>
    public static string ToneListCommand(string volume)
        => $"content query --uri content://media/{(volume == "external" ? "external" : "internal")}/audio/media --projection _id:title";

    /// <summary>Rows of <see cref="ToneListCommand"/>: title → id (first one wins).</summary>
    public static IReadOnlyDictionary<string, long> ParseToneList(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var tones = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var match = System.Text.RegularExpressions.Regex.Match(raw.TrimEnd('\r'), @"_id=(\d+), title=(.*)$");
            if (match.Success)
            {
                tones.TryAdd(match.Groups[2].Value, long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        }

        return tones;
    }

    /// <summary>The command that sets one value (<see cref="SettingKind.Value"/>).</summary>
    public static string PutCommand(SettingDefinition definition, string value)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return $"settings put {definition.Namespace} {definition.Key} {RemoteFiles.Quote(value)}";
    }

    /// <summary>The tone URI Android itself writes (title and canonical flag, like Samsung's and AOSP's picker).</summary>
    public static string ToneUri(string volume, long id, string title)
        => $"content://media/{(volume == "external" ? "external" : "internal")}/audio/media/{id.ToString(CultureInfo.InvariantCulture)}?title={Uri.EscapeDataString(title)}&canonical=1";
}
