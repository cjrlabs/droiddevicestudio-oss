using System.Globalization;
using DroidDeviceStudio.Core.Shell;

namespace DroidDeviceStudio.Core.Messages;

/// <summary>Android's Telephony.BaseMmsColumns.MESSAGE_BOX_*.</summary>
public enum MmsBox
{
    Inbox = 1,
    Sent = 2,
    Draft = 3,
    Outbox = 4,
    Failed = 5,
}

/// <param name="Type">PDU header: 137 from, 151 to, 130 cc, 129 bcc.</param>
public sealed record MmsAddress(string Address, int Type)
{
    public const int From = 137;
    public const int To = 151;
    public const int Cc = 130;
    public const int Bcc = 129;

    /// <summary>What Android stores as "from" of a sent MMS until the network fills in the own number.</summary>
    public const string OwnPlaceholder = "insert-address-token";

    public bool IsPlaceholder => Address.Equals(OwnPlaceholder, StringComparison.OrdinalIgnoreCase);
}

/// <summary>One part of an MMS: text (in <see cref="Text"/>), the layout (SMIL) or an attachment (read on demand).</summary>
public sealed record MmsPart(
    long Id, long MessageId, int Seq, string ContentType, string? Charset, string? Disposition, string? FileName,
    string? ContentId, string? ContentLocation, string? Name, string? Text)
{
    public bool IsText => ContentType.Equals("text/plain", StringComparison.OrdinalIgnoreCase);

    public bool IsSmil => ContentType.Equals("application/smil", StringComparison.OrdinalIgnoreCase);

    /// <summary>Pictures, videos, audio, vCards …: everything that isn't the text or the layout.</summary>
    public bool IsAttachment => !IsText && !IsSmil;

    public bool IsImage => ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    /// <summary>A file name to show and to save under: the sender's name, else one made from the type.</summary>
    public string DisplayName
    {
        get
        {
            var name = new[] { Name, FileName, ContentLocation }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && n != ContentRows.Null)?.Trim();
            if (name is not null)
            {
                return name;
            }

            var slash = ContentType.IndexOf('/', StringComparison.Ordinal);
            var extension = slash >= 0 ? ContentType[(slash + 1)..].Split(';', '+')[0] : "bin";
            return $"attachment-{Id.ToString(CultureInfo.InvariantCulture)}.{(extension == "jpeg" ? "jpg" : extension)}";
        }
    }
}

public sealed record MmsMessage(
    long Id, long ThreadId, DateTimeOffset Date, DateTimeOffset? DateSent, MmsBox Box, int MessageType, bool Read,
    long? SubscriptionId, string? Subject, string? ContentType, string? MessageId, string? TransactionId, long? Size,
    IReadOnlyList<MmsAddress> Addresses, IReadOnlyList<MmsPart> Parts)
{
    public bool IsSent => Box != MmsBox.Inbox;

    /// <summary>The text parts in order, joined by line breaks; the subject if there is no text.</summary>
    public string Body
    {
        get
        {
            var text = string.Join("\n", Parts.Where(p => p.IsText && !string.IsNullOrEmpty(p.Text)).OrderBy(p => p.Seq).Select(p => p.Text));
            return text.Length > 0 ? text : Subject ?? "";
        }
    }

    public IReadOnlyList<MmsPart> Attachments => [.. Parts.Where(p => p.IsAttachment).OrderBy(p => p.Seq)];

    /// <summary>Who sent a received MMS (in a group: one of several).</summary>
    public string? Sender => IsSent ? null : Addresses.FirstOrDefault(a => a.Type == MmsAddress.From && !a.IsPlaceholder)?.Address;

    /// <summary>
    /// The others in the conversation as far as this MMS knows them: sender and recipients without the placeholder.
    /// The thread's participant list (<see cref="MessageParsers.ParseThreadParticipants"/>) is better: it leaves out
    /// the own number, which a received group MMS lists among the recipients.
    /// </summary>
    public IReadOnlyList<string> OtherAddresses
        => [.. Addresses
            .Where(a => !a.IsPlaceholder && (IsSent ? a.Type is MmsAddress.To or MmsAddress.Cc or MmsAddress.Bcc : a.Type == MmsAddress.From))
            .Select(a => a.Address)
            .Distinct(StringComparer.Ordinal)];
}

public static partial class MessageParsers
{
    // Columns that exist since Android 5; an unknown column fails the whole query. Free text last.
    private static readonly string[] MmsColumns = ["_id", "thread_id", "date", "date_sent", "msg_box", "m_type", "read", "sub_id", "ct_t", "m_id", "tr_id", "m_size", "sub"];
    private static readonly string[] PartColumns = ["_id", "mid", "seq", "ct", "chset", "cd", "fn", "cid", "cl", "name", "text"];
    private static readonly string[] AddrColumns = ["msg_id", "type", "charset", "address"];
    private static readonly string[] ThreadColumns = ["_id", "recipient_ids"];
    private static readonly string[] CanonicalColumns = ["_id", "address"];

    public static string MmsCommand { get; } = $"content query --uri content://mms --projection {string.Join(':', MmsColumns)}";

    public static string MmsPartsCommand { get; } = $"content query --uri content://mms/part --projection {string.Join(':', PartColumns)}";

    /// <summary>All addresses at once (one query; per message it's about a second each).</summary>
    public static string MmsAddressesCommand { get; } = $"content query --uri content://mms/addr --projection {string.Join(':', AddrColumns)}";

    /// <summary>Fallback for a provider without the bulk address URI: one query per message, in one shell call.</summary>
    public static string MmsAddressesPerMessageCommand(IEnumerable<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = string.Join(' ', ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));
        return $"for i in {list}; do content query --uri content://mms/$i/addr --projection {string.Join(':', AddrColumns)}; done";
    }

    /// <summary>Threads with their participants (Android leaves the own number out here).</summary>
    public const string ThreadsCommand = "content query --uri 'content://mms-sms/conversations?simple=true' --projection _id:recipient_ids";

    public static string CanonicalAddressesCommand { get; } = $"content query --uri content://mms-sms/canonical-addresses --projection {string.Join(':', CanonicalColumns)}";

    /// <summary>Writes one attachment into a device file (pulled afterwards); the provider streams it with openFile.</summary>
    public static string ReadPartCommand(long partId, string remotePath)
        => $"content read --uri content://mms/part/{partId.ToString(CultureInfo.InvariantCulture)} > {remotePath}";

    /// <summary>Newest first. Parts and addresses belonging to no listed MMS (Android's placeholder rows) are dropped.</summary>
    public static IReadOnlyList<MmsMessage> ParseMms(string mms, string parts, string addresses)
    {
        var partsById = ContentRows.Read(parts, PartColumns)
            .Select(ToPart)
            .OfType<MmsPart>()
            .ToLookup(p => p.MessageId);
        var addressesById = ContentRows.Read(addresses, AddrColumns)
            .Where(r => ContentRows.Number(r, "msg_id") is not null && ContentRows.Value(r, "address") is not null)
            .ToLookup(r => ContentRows.Number(r, "msg_id")!.Value, r => new MmsAddress(ContentRows.Value(r, "address")!, (int)(ContentRows.Number(r, "type") ?? 0)));

        var messages = new List<MmsMessage>();
        foreach (var row in ContentRows.Read(mms, MmsColumns))
        {
            if (ContentRows.Number(row, "_id") is not { } id || ContentRows.Number(row, "date") is not { } date)
            {
                continue;
            }

            messages.Add(new MmsMessage(
                id,
                ContentRows.Number(row, "thread_id") ?? 0,
                FromSeconds(date),
                ContentRows.Number(row, "date_sent") is > 0 and var sent ? FromSeconds(sent) : null,
                ContentRows.Number(row, "msg_box") is { } box && Enum.IsDefined((MmsBox)box) ? (MmsBox)box : MmsBox.Inbox,
                (int)(ContentRows.Number(row, "m_type") ?? 0),
                ContentRows.Number(row, "read") != 0,
                ContentRows.Number(row, "sub_id"),
                ContentRows.Value(row, "sub"),
                ContentRows.Value(row, "ct_t"),
                ContentRows.Value(row, "m_id"),
                ContentRows.Value(row, "tr_id"),
                ContentRows.Number(row, "m_size"),
                [.. addressesById[id]],
                [.. partsById[id].OrderBy(p => p.Seq)]));
        }

        return [.. messages.OrderByDescending(m => m.Date).ThenByDescending(m => m.Id)];
    }

    /// <summary>Thread id → the other participants' addresses (from the threads table and the canonical addresses).</summary>
    public static IReadOnlyDictionary<long, IReadOnlyList<string>> ParseThreadParticipants(string threads, string canonicalAddresses)
    {
        var addresses = new Dictionary<long, string>();
        foreach (var row in ContentRows.Read(canonicalAddresses, CanonicalColumns))
        {
            if (ContentRows.Number(row, "_id") is { } id && ContentRows.Value(row, "address") is { } address)
            {
                addresses[id] = address;
            }
        }

        var participants = new Dictionary<long, IReadOnlyList<string>>();
        foreach (var row in ContentRows.Read(threads, ThreadColumns))
        {
            if (ContentRows.Number(row, "_id") is not { } thread || ContentRows.Value(row, "recipient_ids") is not { } ids)
            {
                continue;
            }

            participants[thread] = [.. ids
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(i => long.TryParse(i, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && addresses.TryGetValue(n, out var a) ? a : null)
                .OfType<string>()];
        }

        return participants;
    }

    private static MmsPart? ToPart(IReadOnlyDictionary<string, string> row)
        => ContentRows.Number(row, "_id") is { } id && ContentRows.Number(row, "mid") is { } mid
            ? new MmsPart(
                id,
                mid,
                (int)(ContentRows.Number(row, "seq") ?? 0),
                ContentRows.Value(row, "ct") ?? "application/octet-stream",
                ContentRows.Value(row, "chset"),
                ContentRows.Value(row, "cd"),
                ContentRows.Value(row, "fn"),
                ContentRows.Value(row, "cid"),
                ContentRows.Value(row, "cl"),
                ContentRows.Value(row, "name"),
                ContentRows.Value(row, "text"))
            : null;

    private static DateTimeOffset FromSeconds(long seconds) => DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, 253402300799));
}
