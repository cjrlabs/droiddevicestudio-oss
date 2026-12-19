using System.Globalization;
using System.Text;

namespace DroidDeviceStudio.Core.Privacy;

/// <summary>
/// The report this app writes about its own crash. It stays on the PC; the user can look at it and send it by e-mail
/// (opt-in, every time). Only the versions and the technical error go in: no device data, no logs, and the Windows
/// user name, PC name and profile path are taken out.
/// </summary>
public static class AppCrashReports
{
    public const string MailAddress = "hallo@cjrlabs.com";

    /// <summary>Some mail programs and Windows itself cut longer mailto links; the body is shortened to fit.</summary>
    public const int MaxMailtoLength = 2000;

    private const string Hidden = "…";

    public static string Build(Exception error, string appVersion, string windowsVersion, string language, DateTimeOffset time, IEnumerable<string?> secrets)
    {
        ArgumentNullException.ThrowIfNull(error);
        var text = new StringBuilder()
            .AppendLine("DroidDevice Studio crash report")
            .AppendLine(CultureInfo.InvariantCulture, $"Version: {appVersion}")
            .AppendLine(CultureInfo.InvariantCulture, $"Windows: {windowsVersion}")
            .AppendLine(CultureInfo.InvariantCulture, $"Language: {language}")
            .AppendLine(CultureInfo.InvariantCulture, $"Time (UTC): {time.UtcDateTime:yyyy-MM-dd HH:mm:ss}")
            .AppendLine()
            .AppendLine(error.ToString())
            .ToString();
        return Anonymize(text, secrets);
    }

    /// <summary>Replaces each secret (longest first, ignoring case) with "…".</summary>
    public static string Anonymize(string text, IEnumerable<string?> secrets)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (var secret in secrets.OfType<string>().Where(s => s.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(s => s.Length))
        {
            text = text.Replace(secret, Hidden, StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }

    /// <summary>
    /// "mailto:" link with subject and body, the body cut (at a line end where possible) so the whole link stays
    /// within <see cref="MaxMailtoLength"/>; <paramref name="cutNote"/> is added when something was left out.
    /// </summary>
    public static string MailtoLink(string address, string subject, string body, string cutNote)
    {
        ArgumentNullException.ThrowIfNull(body);
        var prefix = $"mailto:{address}?subject={Uri.EscapeDataString(subject)}&body=";
        var full = prefix + Uri.EscapeDataString(body);
        if (full.Length <= MaxMailtoLength)
        {
            return full;
        }

        var tail = Uri.EscapeDataString("\n" + cutNote);
        var lines = body.Split('\n');
        var kept = new StringBuilder();
        var length = prefix.Length + tail.Length;
        foreach (var line in lines)
        {
            var piece = Uri.EscapeDataString(line + "\n");
            if (length + piece.Length > MaxMailtoLength)
            {
                break;
            }

            kept.Append(line).Append('\n');
            length += piece.Length;
        }

        return prefix + Uri.EscapeDataString(kept.ToString()) + tail;
    }
}
