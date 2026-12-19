using System.Globalization;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Settings;

namespace DroidDeviceStudio.Device;

/// <summary>Why a setting wasn't applied.</summary>
public enum SettingSkip
{
    /// <summary>The target device doesn't have this setting (e.g. a second SIM's ringtone).</summary>
    NotOnDevice,

    /// <summary>No tone with that title on the target device.</summary>
    ToneMissing,
}

public sealed record SettingsApplyResult(int Applied, IReadOnlyList<(string Id, SettingSkip Reason)> Skipped);

/// <summary>Reads and applies the settings of <see cref="SettingsCatalog"/>; the backup stores what <see cref="ReadAsync"/> returns.</summary>
public interface IDeviceSettingsService
{
    Task<DeviceSettingsData> ReadAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Sets the given settings; volumes are scaled to the device's range, tones found by title.</summary>
    Task<SettingsApplyResult> ApplyAsync(string serial, IReadOnlyList<SavedSetting> settings, CancellationToken cancellationToken);
}

public sealed class DeviceSettingsService(IAdbShell shell) : IDeviceSettingsService
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    public async Task<DeviceSettingsData> ReadAsync(string serial, CancellationToken cancellationToken)
    {
        var (raw, wifi) = await ReadRawAsync(serial, cancellationToken).ConfigureAwait(false);

        // Some tone URIs carry no title (e.g. the alarm on Samsung): look it up, the title is what finds the tone again.
        var values = new Dictionary<string, string>(raw, StringComparer.Ordinal);
        foreach (var definition in SettingsCatalog.All.Where(d => d.Kind == SettingKind.Tone))
        {
            if (values.TryGetValue(definition.Id, out var uri) && SettingsParsers.ParseTone(uri) is { Title: null } tone)
            {
                var output = await shell.RunAsync(serial, $"content query --uri content://media/{tone.Volume}/audio/media/{tone.Id.ToString(CultureInfo.InvariantCulture)} --projection title", cancellationToken, ReadTimeout).ConfigureAwait(false);
                var match = System.Text.RegularExpressions.Regex.Match(output.Output, @"title=(.*)$", System.Text.RegularExpressions.RegexOptions.Multiline);
                if (match.Success)
                {
                    values[definition.Id] = SettingsParsers.ToneUri(tone.Volume, tone.Id, match.Groups[1].Value.TrimEnd('\r'));
                }
            }
        }

        return new DeviceSettingsData { Settings = SettingsParsers.ToSaved(values), Wifi = [.. wifi] };
    }

    private async Task<(IReadOnlyDictionary<string, string> Values, IReadOnlyList<WifiNetwork> Wifi)> ReadRawAsync(string serial, CancellationToken cancellationToken)
    {
        var output = await shell.RunAsync(serial, SettingsParsers.ReadCommand(), cancellationToken, ReadTimeout).ConfigureAwait(false);
        return SettingsParsers.ParseRead(output.Output);
    }

    public async Task<SettingsApplyResult> ApplyAsync(string serial, IReadOnlyList<SavedSetting> settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var (current, _) = await ReadRawAsync(serial, cancellationToken).ConfigureAwait(false);
        var tones = new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.Ordinal);
        var commands = new List<string>();
        var skipped = new List<(string, SettingSkip)>();
        foreach (var setting in settings)
        {
            if (SettingsCatalog.Find(setting.Id) is not { } definition)
            {
                continue;
            }

            // Not there at all on this device (no second SIM, no such switch): leave it alone.
            if (!current.TryGetValue(definition.Id, out var now) || definition.IsMissing(now))
            {
                skipped.Add((definition.Id, SettingSkip.NotOnDevice));
                continue;
            }

            switch (definition.Kind)
            {
                case SettingKind.Value:
                    commands.Add(SettingsParsers.PutCommand(definition, setting.Value));
                    break;

                case SettingKind.Volume:
                    if (SettingsParsers.ParseVolume(now) is not var (_, min, max)
                        || !int.TryParse(setting.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
                    {
                        skipped.Add((definition.Id, SettingSkip.NotOnDevice));
                        break;
                    }

                    var target = SettingsParsers.ScaleVolume(level, setting.Max ?? max, min, max);
                    commands.Add($"cmd media_session volume --stream {definition.Stream.ToString(CultureInfo.InvariantCulture)} --set {target.ToString(CultureInfo.InvariantCulture)} >/dev/null 2>&1");
                    break;

                case SettingKind.Tone:
                    var volume = setting.ToneVolume ?? "internal";
                    if (!tones.TryGetValue(volume, out var list))
                    {
                        list = SettingsParsers.ParseToneList((await shell.RunAsync(serial, SettingsParsers.ToneListCommand(volume), cancellationToken, ReadTimeout).ConfigureAwait(false)).Output);
                        tones[volume] = list;
                    }

                    if (!list.TryGetValue(setting.Value, out var id))
                    {
                        skipped.Add((definition.Id, SettingSkip.ToneMissing));
                        break;
                    }

                    commands.Add(SettingsParsers.PutCommand(definition, SettingsParsers.ToneUri(volume, id, setting.Value)));
                    break;
            }
        }

        if (commands.Count > 0)
        {
            await shell.RunAsync(serial, string.Join("; ", commands), cancellationToken, ReadTimeout).ConfigureAwait(false);
        }

        return new SettingsApplyResult(commands.Count, skipped);
    }
}
