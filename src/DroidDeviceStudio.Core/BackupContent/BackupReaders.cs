using System.Globalization;
using System.Text;
using System.Xml;
using DroidDeviceStudio.Core.Messages;

namespace DroidDeviceStudio.Core.BackupContent;

/// <summary>A contact as read back from a backup's .vcf (only what the browser shows).</summary>
public sealed record BackupContact(string Name, string? Organization, IReadOnlyList<string> Phones, IReadOnlyList<string> Emails);

/// <summary>An SMS or MMS from a backup. <paramref name="Address"/> is the other side ("~"-joined for groups).</summary>
public sealed record BackupMessage(string Address, string? ContactName, DateTimeOffset Date, bool Sent, string Text, int Attachments);

public sealed record BackupCall(string Number, string? ContactName, DateTimeOffset Date, TimeSpan Duration, CallKind Kind);

/// <summary>
/// Reads back what the backup wrote: vCards (Android's export, vCard 2.1 with quoted-printable or 3.0) and the XML
/// files of "SMS Backup &amp; Restore". Lenient: unknown lines and attributes are skipped, broken entries left out.
/// </summary>
public static class BackupReaders
{
    public static IReadOnlyList<BackupContact> ReadVcards(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var contacts = new List<BackupContact>();
        string? fullName = null;
        string? structured = null;
        string? org = null;
        var phones = new List<string>();
        var emails = new List<string>();
        foreach (var line in Unfold(text))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var head = line[..colon];
            var parameters = head.Split(';');
            var name = parameters[0].ToUpperInvariant();
            var dot = name.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0)
            {
                name = name[(dot + 1)..]; // "item1.TEL"
            }

            var value = Decode(line[(colon + 1)..], parameters);
            switch (name)
            {
                case "BEGIN" when value.Equals("VCARD", StringComparison.OrdinalIgnoreCase):
                    fullName = structured = org = null;
                    phones = [];
                    emails = [];
                    break;
                case "FN":
                    fullName = Unescape(value);
                    break;
                case "N":
                    // Family;Given;Middle;Prefix;Suffix → "Given Middle Family".
                    var parts = value.Split(';').Select(Unescape).ToArray();
                    structured = string.Join(' ', new[] { parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(2), parts.ElementAtOrDefault(0) }.Where(p => !string.IsNullOrWhiteSpace(p)));
                    break;
                case "ORG":
                    org = Unescape(value.Split(';')[0]);
                    break;
                case "TEL" when value.Trim().Length > 0:
                    phones.Add(value.Trim());
                    break;
                case "EMAIL" when value.Trim().Length > 0:
                    emails.Add(Unescape(value.Trim()));
                    break;
                case "END" when value.Equals("VCARD", StringComparison.OrdinalIgnoreCase):
                    var display = !string.IsNullOrWhiteSpace(fullName) ? fullName.Trim()
                        : !string.IsNullOrWhiteSpace(structured) ? structured.Trim()
                        : !string.IsNullOrWhiteSpace(org) ? org.Trim()
                        : phones.FirstOrDefault() ?? emails.FirstOrDefault() ?? "";
                    if (display.Length > 0)
                    {
                        contacts.Add(new BackupContact(display, string.IsNullOrWhiteSpace(org) ? null : org.Trim(), phones, emails));
                    }

                    break;
            }
        }

        return [.. contacts.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Continuation lines (vCard 3.0: leading space; 2.1 quoted-printable: "=" at the end) joined.</summary>
    private static IEnumerable<string> Unfold(string text)
    {
        var current = new StringBuilder();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var line in lines)
        {
            if (current.Length > 0 && line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                current.Append(line, 1, line.Length - 1);
                continue;
            }

            if (current.Length > 0 && current[^1] == '=' && current.ToString().Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase))
            {
                current.Length--;
                current.Append(line);
                continue;
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
            }

            current.Clear().Append(line);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static string Decode(string value, string[] parameters)
    {
        if (!parameters.Any(p => p.Equals("ENCODING=QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) || p.Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase)))
        {
            return value;
        }

        var bytes = new List<byte>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '=' && i + 2 < value.Length
                && byte.TryParse(value.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(value[i].ToString()));
            }
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    private static string Unescape(string value)
        => value.Replace("\\n", "\n", StringComparison.OrdinalIgnoreCase).Replace("\\,", ",", StringComparison.Ordinal)
            .Replace("\\;", ";", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);

    /// <summary>messages.xml: SMS and MMS, oldest first. MMS text comes from its text parts; other parts count as attachments.</summary>
    public static IReadOnlyList<BackupMessage> ReadMessages(Stream xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var messages = new List<BackupMessage>();
        using var reader = XmlReader.Create(xml, Safe);
        BackupMessage? mms = null;
        var mmsText = new StringBuilder();
        var mmsAttachments = 0;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "sms")
            {
                if (Long(reader.GetAttribute("date")) is { } date)
                {
                    var type = Long(reader.GetAttribute("type")) ?? 1;
                    messages.Add(new BackupMessage(reader.GetAttribute("address") ?? "", Name(reader.GetAttribute("contact_name")),
                        DateTimeOffset.FromUnixTimeMilliseconds(date), type != 1, reader.GetAttribute("body") ?? "", 0));
                }
            }
            else if (reader.NodeType == XmlNodeType.Element && reader.Name == "mms")
            {
                mmsText.Clear();
                mmsAttachments = 0;
                mms = Long(reader.GetAttribute("date")) is { } date
                    ? new BackupMessage(reader.GetAttribute("address") ?? "", Name(reader.GetAttribute("contact_name")),
                        DateTimeOffset.FromUnixTimeMilliseconds(date), (Long(reader.GetAttribute("msg_box")) ?? 1) != 1, "", 0)
                    : null;
                if (reader.IsEmptyElement && mms is not null)
                {
                    messages.Add(mms);
                    mms = null;
                }
            }
            else if (reader.NodeType == XmlNodeType.Element && reader.Name == "part" && mms is not null)
            {
                var type = reader.GetAttribute("ct") ?? "";
                if (type == "text/plain" && reader.GetAttribute("text") is { } text && text != "null")
                {
                    mmsText.Append(mmsText.Length > 0 ? "\n" : "").Append(text);
                }
                else if (type != "application/smil")
                {
                    mmsAttachments++;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Name == "mms" && mms is not null)
            {
                messages.Add(mms with { Text = mmsText.ToString(), Attachments = mmsAttachments });
                mms = null;
            }
        }

        return [.. messages.OrderBy(m => m.Date)];
    }

    public static IReadOnlyList<BackupCall> ReadCalls(Stream xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var calls = new List<BackupCall>();
        using var reader = XmlReader.Create(xml, Safe);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "call" && Long(reader.GetAttribute("date")) is { } date)
            {
                var kind = Long(reader.GetAttribute("type")) is { } t && Enum.IsDefined((CallKind)t) ? (CallKind)t : CallKind.Incoming;
                calls.Add(new BackupCall(reader.GetAttribute("number") ?? "", Name(reader.GetAttribute("contact_name")),
                    DateTimeOffset.FromUnixTimeMilliseconds(date), TimeSpan.FromSeconds(Long(reader.GetAttribute("duration")) ?? 0), kind));
            }
        }

        return [.. calls.OrderByDescending(c => c.Date)];
    }

    private static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true };

    private static long? Long(string? value) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string? Name(string? value) => value is null or "" or "(Unknown)" or "null" ? null : value;
}
