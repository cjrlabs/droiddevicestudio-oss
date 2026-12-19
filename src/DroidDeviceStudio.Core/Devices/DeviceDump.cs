using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Devices;

/// <summary>The parts of the full device dump, in display order.</summary>
public enum DumpSection
{
    /// <summary><c>getprop</c>: build, hardware, boot and vendor properties.</summary>
    Properties,
    SystemSettings,
    SecureSettings,
    GlobalSettings,

    /// <summary><c>pm list features</c>: what the hardware and system support.</summary>
    Features,
    Libraries,
    Cpu,
    Memory,
    Kernel,
    Display,
}

/// <param name="IsPersonal">Identifies the phone or its owner (serial number, Android ID, Bluetooth address, device name …).</param>
public sealed record DumpEntry(DumpSection Section, string Key, string Value, bool IsPersonal);

public static partial class DeviceDumpParsers
{
    private const string Marker = "@@dds:";

    /// <summary>Everything in one shell call; each part starts with a marker line.</summary>
    public static readonly string Command = string.Join("; ",
        Part(DumpSection.Properties, "getprop"),
        Part(DumpSection.SystemSettings, "settings list system"),
        Part(DumpSection.SecureSettings, "settings list secure"),
        Part(DumpSection.GlobalSettings, "settings list global"),
        Part(DumpSection.Features, "pm list features"),
        Part(DumpSection.Libraries, "pm list libraries"),
        Part(DumpSection.Cpu, "cat /proc/cpuinfo"),
        Part(DumpSection.Memory, "cat /proc/meminfo"),
        Part(DumpSection.Kernel, "uname -a"),
        Part(DumpSection.Display, "wm size; wm density"));

    /// <summary>Shown instead of a personal value.</summary>
    public const string Hidden = "••••••";

    private static string Part(DumpSection section, string command) => $"echo '{Marker}{section}'; {command} 2>/dev/null";

    public static IReadOnlyList<DumpEntry> Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var entries = new List<(DumpSection Section, string Key, StringBuilder Value)>();
        DumpSection? section = null;
        string? cpuPrefix = null;
        var inProperty = false; // a getprop value that spans lines continues until its closing bracket

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith(Marker, StringComparison.Ordinal))
            {
                section = Enum.TryParse<DumpSection>(line[Marker.Length..], out var s) ? s : null;
                cpuPrefix = null;
                inProperty = false;
                continue;
            }

            switch (section)
            {
                case DumpSection.Properties:
                    if (inProperty && entries.Count > 0)
                    {
                        AppendLine(entries[^1].Value, line.EndsWith(']') ? line[..^1] : line);
                        inProperty = !line.EndsWith(']');
                    }
                    else if (Property().Match(line) is { Success: true } p)
                    {
                        var value = p.Groups[2].Value;
                        inProperty = !value.EndsWith(']');
                        entries.Add((DumpSection.Properties, p.Groups[1].Value, new StringBuilder(inProperty ? value : value[..^1])));
                    }

                    break;

                case DumpSection.SystemSettings or DumpSection.SecureSettings or DumpSection.GlobalSettings:
                    if (Setting().Match(line) is { Success: true } m)
                    {
                        entries.Add((section.Value, m.Groups[1].Value, new StringBuilder(m.Groups[2].Value)));
                    }
                    else if (entries.Count > 0 && entries[^1].Section == section)
                    {
                        AppendLine(entries[^1].Value, line); // a value with line breaks (some settings hold JSON)
                    }

                    break;

                case DumpSection.Features or DumpSection.Libraries:
                    var colon = line.IndexOf(':', StringComparison.Ordinal);
                    if (colon > 0 && line[(colon + 1)..].Trim() is { Length: > 0 } item)
                    {
                        var eq = item.IndexOf('=', StringComparison.Ordinal);
                        entries.Add((section.Value, eq > 0 ? item[..eq] : item, new StringBuilder(eq > 0 ? item[(eq + 1)..] : "")));
                    }

                    break;

                case DumpSection.Cpu or DumpSection.Memory or DumpSection.Display:
                    if (line.Length == 0)
                    {
                        cpuPrefix = null;
                        break;
                    }

                    var sep = line.IndexOf(':', StringComparison.Ordinal);
                    if (sep <= 0)
                    {
                        break;
                    }

                    var key = line[..sep].Trim();
                    var val = line[(sep + 1)..].Trim();
                    if (section == DumpSection.Cpu && key == "processor")
                    {
                        cpuPrefix = $"CPU {val} · ";
                        break;
                    }

                    entries.Add((section.Value, (cpuPrefix ?? "") + key, new StringBuilder(val)));
                    break;

                case DumpSection.Kernel when line.Length > 0:
                    entries.Add((DumpSection.Kernel, "uname -a", new StringBuilder(line)));
                    break;
            }
        }

        return [.. entries.Select(e =>
        {
            var value = e.Value.ToString();
            return new DumpEntry(e.Section, e.Key, value, IsPersonal(e.Key, value));
        })];
    }

    private static void AppendLine(StringBuilder value, string line) => value.Append('\n').Append(line);

    /// <summary>
    /// Values that identify the phone or its owner. By key (serial numbers, IMEI, Android ID, MAC and Bluetooth
    /// addresses, the device name) unless the value is only a switch, and by value (e-mail and MAC addresses,
    /// a value that is just an IMEI-like number) wherever they appear.
    /// </summary>
    public static bool IsPersonal(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
        {
            return false;
        }

        if (PersonalKey().IsMatch(key) && !Switch().IsMatch(value))
        {
            return true;
        }

        return Email().IsMatch(value) || MacAddress().IsMatch(value) || ImeiLike().IsMatch(value);
    }

    /// <summary>
    /// A self-contained web page (no scripts, no external files): title, header lines, a table of contents and one
    /// table per section that can be folded. Prints well; light and dark follow the viewer's system.
    /// </summary>
    public static string ExportHtml(
        IEnumerable<DumpEntry> entries, string title, IReadOnlyList<string> header, Func<DumpSection, string> sectionName, bool hidePersonal, string language)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(sectionName);
        static string E(string text) => System.Net.WebUtility.HtmlEncode(text);
        var groups = entries.GroupBy(e => e.Section).ToList();
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"").Append(E(language)).Append("\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>").Append(E(title)).Append("</title><style>")
            .Append(":root{color-scheme:light dark;--fg:#1d1d1f;--sub:#6e6e73;--line:#e5e5ea;--bg:#fff;--card:#f5f5f7;--accent:#007f66}")
            .Append("@media(prefers-color-scheme:dark){:root{--fg:#f5f5f7;--sub:#a1a1a6;--line:#3a3a3c;--bg:#1c1c1e;--card:#2c2c2e;--accent:#40cfae}}")
            .Append("body{font-family:'Segoe UI Variable','Segoe UI',system-ui,sans-serif;background:var(--bg);color:var(--fg);max-width:1100px;margin:40px auto;padding:0 24px;line-height:1.45}")
            .Append("h1{font-size:28px;margin:0}.sub{color:var(--sub);margin:4px 0 0}nav{margin:24px 0;display:flex;flex-wrap:wrap;gap:8px}")
            .Append("nav a{background:var(--card);border-radius:999px;padding:4px 12px;color:var(--fg);text-decoration:none;font-size:14px}nav a span{color:var(--sub)}")
            .Append("details{margin:16px 0;border:1px solid var(--line);border-radius:12px;overflow:hidden}summary{cursor:pointer;padding:12px 16px;font-weight:600;background:var(--card)}")
            .Append("summary span{color:var(--sub);font-weight:400}table{border-collapse:collapse;width:100%;table-layout:fixed}")
            .Append("td{padding:5px 16px;border-top:1px solid var(--line);vertical-align:top;font-family:'Cascadia Mono',Consolas,monospace;font-size:12.5px;overflow-wrap:anywhere;white-space:pre-wrap}")
            .Append("td:first-child{width:38%}td:last-child{color:var(--sub)}.hidden{font-style:italic}")
            .Append("footer{color:var(--sub);font-size:13px;margin:32px 0}@media print{details{break-inside:auto}summary{background:none}nav{display:none}}")
            .Append("</style></head><body>");
        html.Append("<h1>").Append(E(title)).Append("</h1>");
        foreach (var line in header)
        {
            html.Append("<p class=\"sub\">").Append(E(line)).Append("</p>");
        }

        html.Append("<nav>");
        foreach (var group in groups)
        {
            html.Append(CultureInfo.InvariantCulture, $"<a href=\"#{group.Key}\">{E(sectionName(group.Key))} <span>{group.Count()}</span></a>");
        }

        html.Append("</nav>");
        foreach (var group in groups)
        {
            html.Append(CultureInfo.InvariantCulture, $"<details open id=\"{group.Key}\"><summary>{E(sectionName(group.Key))} <span>({group.Count()})</span></summary><table>");
            foreach (var entry in group)
            {
                var hidden = hidePersonal && entry.IsPersonal;
                html.Append("<tr><td>").Append(E(entry.Key)).Append(hidden ? "</td><td class=\"hidden\">" : "</td><td>")
                    .Append(E(hidden ? Hidden : entry.Value)).Append("</td></tr>");
            }

            html.Append("</table></details>");
        }

        html.Append("<footer>DroidDevice Studio</footer></body></html>");
        return html.ToString();
    }

    /// <summary>A plain-text export: header lines, then each section with "key = value" lines.</summary>
    public static string Export(IEnumerable<DumpEntry> entries, IReadOnlyList<string> header, Func<DumpSection, string> sectionName, bool hidePersonal)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(sectionName);
        var text = new StringBuilder();
        foreach (var line in header)
        {
            text.Append(line).Append('\n');
        }

        DumpSection? current = null;
        foreach (var entry in entries)
        {
            if (entry.Section != current)
            {
                current = entry.Section;
                text.Append('\n').Append("== ").Append(sectionName(entry.Section)).Append(" ==\n");
            }

            var value = hidePersonal && entry.IsPersonal ? Hidden : entry.Value;
            text.Append(entry.Key);
            if (value.Length > 0)
            {
                text.Append(" = ").Append(value.Replace("\n", "\n    ", StringComparison.Ordinal));
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    [GeneratedRegex(@"^\[(.+?)\]: \[(.*)$")]
    private static partial Regex Property();

    [GeneratedRegex(@"^([A-Za-z0-9_.:\-]+)=(.*)$")]
    private static partial Regex Setting();

    [GeneratedRegex(@"serial(no|number|_?num)?$|\.serial$|_serial|imei|meid|iccid|imsi|msisdn|android_id|bluetooth_address|bluetooth_name|device_name|macaddr|mac_addr|wifimac|btmac|[._]mac$|\.did$|\bem\.did\b|account_name|e?mail", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalKey();

    [GeneratedRegex(@"^(0|1|-1|true|false|null|on|off|enabled|disabled)$", RegexOptions.IgnoreCase)]
    private static partial Regex Switch();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}\b")]
    private static partial Regex MacAddress();

    [GeneratedRegex(@"^\s*[0-9]{15}\s*$")]
    private static partial Regex ImeiLike();
}
