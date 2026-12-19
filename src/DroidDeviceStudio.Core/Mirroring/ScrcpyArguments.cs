using System.Globalization;

namespace DroidDeviceStudio.Core.Mirroring;

/// <summary>What the user chose before starting the mirror window.</summary>
/// <param name="WindowTitle">The device name, so several windows can be told apart.</param>
/// <param name="Audio">Play the device's sound on the PC (Android 11 and newer; older ones mirror without sound).</param>
/// <param name="ScreenOff">Turn the phone's own screen off while mirroring (it keeps running and is mirrored).</param>
/// <param name="RecordPath">Also record to this .mp4 file; null = no recording.</param>
/// <param name="Quality">Picture size and data rate.</param>
/// <param name="Window">Where the window opens (its content area, screen pixels); null = scrcpy decides.</param>
/// <param name="DisplayId">Which screen of the device (AYN Thor, Galaxy Flip's cover screen); null = the main one.</param>
public sealed record MirrorOptions(
    string WindowTitle,
    bool Audio = true,
    bool ScreenOff = false,
    string? RecordPath = null,
    MirrorQuality Quality = MirrorQuality.Original,
    WindowBounds? Window = null,
    int? DisplayId = null);

/// <summary>A screen of the device that scrcpy can mirror (only those that are on right now).</summary>
public sealed record MirrorDisplay(int Id, int Width, int Height);

/// <summary>Picture quality of the mirror.</summary>
public enum MirrorQuality
{
    /// <summary>The device's full resolution (scrcpy's default, 8 Mbit/s).</summary>
    Original,

    /// <summary>At most 1920 px on the long side: sharp on a PC screen, less to decode.</summary>
    FullHd,

    /// <summary>1280 px, 4 Mbit/s, 30 fps: for slow PCs, USB 2.0 or a wireless connection.</summary>
    Saver,
}

/// <summary>A window's content area in screen pixels.</summary>
public sealed record WindowBounds(int X, int Y, int Width, int Height);

/// <summary>Reads where a program's window is (Windows API, behind this interface for tests).</summary>
public interface IWindowTracker
{
    /// <summary>
    /// The content area of the process's main window, or null when it has none yet or is not in a normal state
    /// (minimized, maximized, full screen): those positions are not worth restoring.
    /// </summary>
    WindowBounds? Read(int processId);

    /// <summary>The top of the window lies on a connected screen (a saved position may be on a monitor that is gone).</summary>
    bool IsOnScreen(WindowBounds bounds);
}

/// <summary>How the mirror window ended.</summary>
public enum MirrorEnd
{
    /// <summary>Closed by the user (window or "Stop").</summary>
    Closed,

    /// <summary>The device went away while mirroring (unplugged, restarted).</summary>
    Disconnected,

    /// <summary>scrcpy could not start or stopped with an error.</summary>
    Failed,
}

public static class ScrcpyArguments
{
    /// <summary>Mirroring needs Android 5.0 (scrcpy's minimum); sound needs Android 11.</summary>
    public const int AudioMinSdk = 30;

    public static IReadOnlyList<string> Build(string serial, MirrorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var arguments = new List<string> { "--serial=" + serial, "--window-title=" + options.WindowTitle, "--stay-awake" };
        if (!options.Audio)
        {
            arguments.Add("--no-audio");
        }

        if (options.ScreenOff)
        {
            arguments.Add("--turn-screen-off");
        }

        if (options.DisplayId is > 0 and var display)
        {
            arguments.Add("--display-id=" + display.ToString(CultureInfo.InvariantCulture));
        }

        if (options.RecordPath is { } path)
        {
            arguments.Add("--record=" + path);
        }

        switch (options.Quality)
        {
            case MirrorQuality.FullHd:
                arguments.Add("--max-size=1920");
                break;
            case MirrorQuality.Saver:
                arguments.AddRange(["--max-size=1280", "--video-bit-rate=4M", "--max-fps=30"]);
                break;
        }

        if (options.Window is { Width: > 0, Height: > 0 } window)
        {
            arguments.AddRange(
            [
                "--window-x=" + window.X.ToString(CultureInfo.InvariantCulture),
                "--window-y=" + window.Y.ToString(CultureInfo.InvariantCulture),
                "--window-width=" + window.Width.ToString(CultureInfo.InvariantCulture),
                "--window-height=" + window.Height.ToString(CultureInfo.InvariantCulture),
            ]);
        }

        return arguments;
    }

    /// <summary>Lists the screens scrcpy can mirror (takes about a second: it starts its server on the device).</summary>
    public static IReadOnlyList<string> ListDisplays(string serial) => ["--serial=" + serial, "--list-displays"];

    /// <summary>"    --display-id=0    (1080x2640)" lines of <see cref="ListDisplays"/>.</summary>
    public static IReadOnlyList<MirrorDisplay> ParseDisplays(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var displays = new List<MirrorDisplay>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("--display-id=", StringComparison.Ordinal))
            {
                continue;
            }

            var open = line.IndexOf('(', StringComparison.Ordinal);
            var close = line.IndexOf(')', StringComparison.Ordinal);
            var idText = line["--display-id=".Length..].Split(' ', 2)[0];
            if (!int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || displays.Any(d => d.Id == id))
            {
                continue;
            }

            var size = open >= 0 && close > open ? line[(open + 1)..close].Split('x') : [];
            displays.Add(size.Length == 2
                && int.TryParse(size[0], NumberStyles.None, CultureInfo.InvariantCulture, out var w)
                && int.TryParse(size[1], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
                ? new MirrorDisplay(id, w, h)
                : new MirrorDisplay(id, 0, 0));
        }

        return displays;
    }

    /// <summary>scrcpy's exit codes: 0 closed, 2 device disconnected, anything else an error.</summary>
    public static MirrorEnd Classify(int exitCode) => exitCode switch
    {
        0 => MirrorEnd.Closed,
        2 => MirrorEnd.Disconnected,
        _ => MirrorEnd.Failed,
    };

    /// <summary>The last "ERROR: …" line scrcpy printed (the reason it gave up), without the prefix.</summary>
    public static string? LastError(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Split('\n')
            .Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal)) is { } line
            ? line["ERROR:".Length..].Trim()
            : null;
    }
}
