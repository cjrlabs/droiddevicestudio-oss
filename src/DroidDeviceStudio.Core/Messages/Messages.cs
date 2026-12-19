using System.Globalization;
using System.Text;
using System.Xml;
using DroidDeviceStudio.Core.Shell;

namespace DroidDeviceStudio.Core.Messages;

/// <summary>Android's Telephony.Sms.MESSAGE_TYPE_*.</summary>
public enum SmsKind
{
    Received = 1,
    Sent = 2,
    Draft = 3,
    Outbox = 4,
    Failed = 5,
    Queued = 6,
}

/// <summary>Android's CallLog.Calls.*_TYPE.</summary>
public enum CallKind
{
    Incoming = 1,
    Outgoing = 2,
    Missed = 3,
    Voicemail = 4,
    Rejected = 5,
    Blocked = 6,
    AnsweredElsewhere = 7,
}

/// <param name="Address">The other side's number (or a sender name like "DHL").</param>
/// <param name="SubscriptionId">Android's subscription id (not the SIM slot); kept for the backup.</param>
public sealed record SmsMessage(long Id, long ThreadId, string Address, DateTimeOffset Date, SmsKind Kind, bool Read, long? SubscriptionId, string Body);

/// <param name="Name">The name the phone stored with the call (from the contacts at that time), if any.</param>
public sealed record CallEntry(long Id, string Number, DateTimeOffset Date, TimeSpan Duration, CallKind Kind, int Presentation, string? SubscriptionId, string? Name);

/// <summary>
/// SMS and call log through the adb shell, which holds READ_SMS and READ_CALL_LOG on its own (no companion needed).
/// Free text (body, name) is always the last column, see <see cref="ContentRows"/>.
/// </summary>
public static partial class MessageParsers
{
    // sub_id exists since Android 5.1 (the feature's minimum); an unknown column fails the whole query.
    private static readonly string[] SmsColumns = ["_id", "thread_id", "address", "date", "type", "read", "sub_id", "body"];
    private static readonly string[] CallColumns = ["_id", "number", "date", "duration", "type", "presentation", "subscription_id", "name"];
    private static readonly string[] PhoneColumns = ["data1", "display_name"];

    public static string SmsCommand { get; } = $"content query --uri content://sms --projection {string.Join(':', SmsColumns)}";

    public static string CallsCommand { get; } = $"content query --uri content://call_log/calls --projection {string.Join(':', CallColumns)}";

    /// <summary>Numbers and names of all contacts, to show names instead of numbers.</summary>
    public static string ContactPhonesCommand { get; } = $"content query --uri content://com.android.contacts/data/phones --projection {string.Join(':', PhoneColumns)}";

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<SmsMessage> ParseSms(string output)
    {
        var messages = new List<SmsMessage>();
        foreach (var row in ContentRows.Read(output, SmsColumns))
        {
            if (ContentRows.Number(row, "_id") is not { } id || ContentRows.Number(row, "date") is not { } date)
            {
                continue;
            }

            messages.Add(new SmsMessage(
                id,
                ContentRows.Number(row, "thread_id") ?? 0,
                ContentRows.Value(row, "address") ?? "",
                FromMilliseconds(date),
                ContentRows.Number(row, "type") is { } type && Enum.IsDefined((SmsKind)type) ? (SmsKind)type : SmsKind.Received,
                ContentRows.Number(row, "read") != 0,
                ContentRows.Number(row, "sub_id"),
                ContentRows.Value(row, "body") ?? ""));
        }

        return [.. messages.OrderByDescending(m => m.Date).ThenByDescending(m => m.Id)];
    }

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<CallEntry> ParseCalls(string output)
    {
        var calls = new List<CallEntry>();
        foreach (var row in ContentRows.Read(output, CallColumns))
        {
            if (ContentRows.Number(row, "_id") is not { } id || ContentRows.Number(row, "date") is not { } date)
            {
                continue;
            }

            calls.Add(new CallEntry(
                id,
                ContentRows.Value(row, "number") ?? "",
                FromMilliseconds(date),
                TimeSpan.FromSeconds(Math.Max(0, ContentRows.Number(row, "duration") ?? 0)),
                ContentRows.Number(row, "type") is { } type && Enum.IsDefined((CallKind)type) ? (CallKind)type : CallKind.Incoming,
                (int)(ContentRows.Number(row, "presentation") ?? 1),
                ContentRows.Value(row, "subscription_id"),
                ContentRows.Value(row, "name")));
        }

        return [.. calls.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id)];
    }

    /// <summary>Number key → contact name (first one wins).</summary>
    public static IReadOnlyDictionary<string, string> ParseContactPhones(string output)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in ContentRows.Read(output, PhoneColumns))
        {
            if (ContentRows.Value(row, "data1") is { } number && NumberKey(number) is { } key && ContentRows.Value(row, "display_name") is { } name)
            {
                names.TryAdd(key, name);
            }
        }

        return names;
    }

    public static int CountRows(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Split('\n').Count(l => l.StartsWith("Row: ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Compares numbers written differently ("0151 123 4567", "+49 151 1234567"): the last 9 digits. Short numbers
    /// (service codes) and sender names compare as they are.
    /// </summary>
    public static string? NumberKey(string number)
    {
        ArgumentNullException.ThrowIfNull(number);
        var digits = new string([.. number.Where(char.IsAsciiDigit)]);
        if (digits.Length >= 7 && digits.Length * 2 >= number.Count(c => !char.IsWhiteSpace(c)))
        {
            return digits.Length > 9 ? digits[^9..] : digits;
        }

        var text = number.Trim();
        return text.Length > 0 ? text.ToUpperInvariant() : null;
    }

    // ---- Backup in the format of "SMS Backup & Restore" (SyncTech), so it can be restored with that app ----

    /// <summary>SMS and MMS in one file, oldest first, as "SMS Backup &amp; Restore" writes it.</summary>
    /// <param name="participants">Thread id → the other participants (for the MMS "address"), null if unknown.</param>
    /// <param name="attachment">Part id → the attachment's bytes; null leaves the data out (the text stays).</param>
    public static string MessagesBackupXml(
        IReadOnlyList<SmsMessage> sms, IReadOnlyList<MmsMessage> mms, Func<string, string?> contactName,
        Func<long, IReadOnlyList<string>?> participants, Func<long, byte[]?> attachment, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sms);
        ArgumentNullException.ThrowIfNull(mms);
        ArgumentNullException.ThrowIfNull(contactName);
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(attachment);
        var items = sms.Select(m => (m.Date, m.Id, Sms: (SmsMessage?)m, Mms: (MmsMessage?)null))
            .Concat(mms.Select(m => (m.Date, m.Id, Sms: (SmsMessage?)null, Mms: (MmsMessage?)m)))
            .OrderBy(i => i.Date)
            .ThenBy(i => i.Id);
        return WriteXml("smses", sms.Count + mms.Count, now, writer =>
        {
            foreach (var item in items)
            {
                if (item.Mms is { } multimedia)
                {
                    WriteMms(writer, multimedia, contactName, participants(multimedia.ThreadId), attachment);
                    continue;
                }

                var m = item.Sms!;
                writer.WriteStartElement("sms");
                writer.WriteAttributeString("protocol", "0");
                writer.WriteAttributeString("address", m.Address);
                writer.WriteAttributeString("date", Milliseconds(m.Date));
                writer.WriteAttributeString("type", ((int)m.Kind).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("subject", "null");
                writer.WriteAttributeString("body", m.Body);
                writer.WriteAttributeString("toa", "null");
                writer.WriteAttributeString("sc_toa", "null");
                writer.WriteAttributeString("service_center", "null");
                writer.WriteAttributeString("read", m.Read ? "1" : "0");
                writer.WriteAttributeString("status", "-1");
                writer.WriteAttributeString("locked", "0");
                writer.WriteAttributeString("date_sent", "0");
                writer.WriteAttributeString("sub_id", m.SubscriptionId?.ToString(CultureInfo.InvariantCulture) ?? "-1");
                writer.WriteAttributeString("readable_date", ReadableDate(m.Date));
                writer.WriteAttributeString("contact_name", contactName(m.Address) ?? "(Unknown)");
                writer.WriteEndElement();
            }
        });
    }

    private static void WriteMms(XmlWriter writer, MmsMessage m, Func<string, string?> contactName, IReadOnlyList<string>? others, Func<long, byte[]?> attachment)
    {
        var addresses = others is { Count: > 0 } ? others : m.OtherAddresses;
        var names = addresses.Select(a => contactName(a)).OfType<string>().ToList();
        writer.WriteStartElement("mms");
        writer.WriteAttributeString("date", Milliseconds(m.Date));
        writer.WriteAttributeString("rr", "null");
        writer.WriteAttributeString("sub", m.Subject ?? "null");
        writer.WriteAttributeString("ct_t", m.ContentType ?? "application/vnd.wap.multipart.related");
        writer.WriteAttributeString("read_status", "null");
        writer.WriteAttributeString("seen", "1");
        writer.WriteAttributeString("msg_box", ((int)m.Box).ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("address", string.Join('~', addresses));
        writer.WriteAttributeString("sub_cs", "null");
        writer.WriteAttributeString("resp_st", "null");
        writer.WriteAttributeString("retr_st", "null");
        writer.WriteAttributeString("d_tm", "null");
        writer.WriteAttributeString("text_only", m.Attachments.Count == 0 ? "1" : "0");
        writer.WriteAttributeString("exp", "null");
        writer.WriteAttributeString("locked", "0");
        writer.WriteAttributeString("m_id", m.MessageId ?? "null");
        writer.WriteAttributeString("st", "null");
        writer.WriteAttributeString("retr_txt_cs", "null");
        writer.WriteAttributeString("retr_txt", "null");
        writer.WriteAttributeString("creator", "null");
        writer.WriteAttributeString("date_sent", m.DateSent is { } sent ? sent.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : "0");
        writer.WriteAttributeString("read", m.Read ? "1" : "0");
        writer.WriteAttributeString("m_size", m.Size?.ToString(CultureInfo.InvariantCulture) ?? "null");
        writer.WriteAttributeString("rpt_a", "null");
        writer.WriteAttributeString("ct_cls", "null");
        writer.WriteAttributeString("pri", "null");
        writer.WriteAttributeString("sub_id", m.SubscriptionId?.ToString(CultureInfo.InvariantCulture) ?? "-1");
        writer.WriteAttributeString("tr_id", m.TransactionId ?? "null");
        writer.WriteAttributeString("resp_txt", "null");
        writer.WriteAttributeString("ct_l", "null");
        writer.WriteAttributeString("m_cls", "null");
        writer.WriteAttributeString("d_rpt", "null");
        writer.WriteAttributeString("v", "null");
        writer.WriteAttributeString("m_type", m.MessageType.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("readable_date", ReadableDate(m.Date));
        writer.WriteAttributeString("contact_name", names.Count > 0 ? string.Join(", ", names) : "(Unknown)");

        writer.WriteStartElement("parts");
        foreach (var p in m.Parts)
        {
            writer.WriteStartElement("part");
            writer.WriteAttributeString("seq", p.Seq.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("ct", p.ContentType);
            writer.WriteAttributeString("name", p.Name ?? "null");
            writer.WriteAttributeString("chset", p.Charset ?? "null");
            writer.WriteAttributeString("cd", p.Disposition ?? "null");
            writer.WriteAttributeString("fn", p.FileName ?? "null");
            writer.WriteAttributeString("cid", p.ContentId ?? "null");
            writer.WriteAttributeString("cl", p.ContentLocation ?? "null");
            writer.WriteAttributeString("ctt_s", "null");
            writer.WriteAttributeString("ctt_t", "null");
            writer.WriteAttributeString("text", p.Text ?? "null");
            if (p.IsAttachment && attachment(p.Id) is { } data)
            {
                writer.WriteAttributeString("data", Convert.ToBase64String(data));
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteStartElement("addrs");
        foreach (var a in m.Addresses)
        {
            writer.WriteStartElement("addr");
            writer.WriteAttributeString("address", a.Address);
            writer.WriteAttributeString("type", a.Type.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("charset", "106");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    public static string CallsBackupXml(IReadOnlyList<CallEntry> calls, Func<string, string?> contactName, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(contactName);
        return WriteXml("calls", calls.Count, now, writer =>
        {
            foreach (var c in calls.OrderBy(c => c.Date))
            {
                writer.WriteStartElement("call");
                writer.WriteAttributeString("number", c.Number);
                writer.WriteAttributeString("duration", ((long)c.Duration.TotalSeconds).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("date", Milliseconds(c.Date));
                writer.WriteAttributeString("type", ((int)c.Kind).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("presentation", c.Presentation.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("subscription_id", c.SubscriptionId ?? "null");
                writer.WriteAttributeString("readable_date", ReadableDate(c.Date));
                writer.WriteAttributeString("contact_name", c.Name ?? contactName(c.Number) ?? "(Unknown)");
                writer.WriteEndElement();
            }
        });
    }

    private static string WriteXml(string root, int count, DateTimeOffset now, Action<XmlWriter> items)
    {
        var text = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            Indent = true,
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize, // line breaks inside a message stay line breaks
        };
        using (var writer = XmlWriter.Create(text, settings))
        {
            writer.WriteStartElement(root);
            writer.WriteAttributeString("count", count.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("backup_set", Guid.NewGuid().ToString());
            writer.WriteAttributeString("backup_date", Milliseconds(now));
            writer.WriteAttributeString("type", "full");
            items(writer);
            writer.WriteEndElement();
        }

        return "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?>\n" + text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static DateTimeOffset FromMilliseconds(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(ms, 0, 253402300799999));

    private static string Milliseconds(DateTimeOffset date) => date.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    private static string ReadableDate(DateTimeOffset date) => date.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
}
