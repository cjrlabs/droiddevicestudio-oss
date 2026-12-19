using System.Text;
using System.Text.Json;

namespace DroidDeviceStudio.Core.Contacts;

/// <summary>A phone number or e-mail address with Android's type (ContactsContract: 1 home, 2 mobile, 3 work …).</summary>
/// <param name="Label">Only for custom types (type 0): the label the user typed.</param>
public sealed record ContactValue(string Value, int Type, string? Label);

/// <summary>Where a contact is stored, as the PC shows it.</summary>
public enum ContactAccountKind
{
    Google,
    Phone,
    Sim1,
    Sim2,
    WhatsApp,
    Other,
}

/// <summary>One contact as the Contacts app shows it (all its accounts merged).</summary>
/// <param name="Accounts">Android account types, e.g. "com.google", "vnd.sec.contact.sim".</param>
public sealed record Contact(
    long Id,
    string Name,
    bool Starred,
    bool HasPhoto,
    string? Organization,
    IReadOnlyList<ContactValue> Phones,
    IReadOnlyList<ContactValue> Emails,
    IReadOnlyList<string> Accounts);

public static class ContactParsers
{
    /// <summary>Rows of the companion path <c>contacts</c>; rows without an id are skipped.</summary>
    public static IReadOnlyList<Contact> ParseContacts(IEnumerable<JsonElement> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var contacts = new List<Contact>();
        foreach (var row in rows)
        {
            if (!row.TryGetProperty("id", out var id) || !id.TryGetInt64(out var contactId))
            {
                continue;
            }

            contacts.Add(new Contact(
                contactId,
                Text(row, "n") ?? "",
                row.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.True,
                row.TryGetProperty("ph", out var ph) && ph.ValueKind == JsonValueKind.True,
                Text(row, "o"),
                Values(row, "p"),
                Values(row, "e"),
                row.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.Array
                    ? [.. a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)]
                    : []));
        }

        return contacts;
    }

    /// <summary>Rows of <c>contacts/vcard</c>: contact id → vCard text.</summary>
    public static IReadOnlyDictionary<long, string> ParseVcards(IEnumerable<JsonElement> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var result = new Dictionary<long, string>();
        foreach (var row in rows)
        {
            if (row.TryGetProperty("id", out var id) && id.TryGetInt64(out var contactId) && Text(row, "v") is { } vcard
                && vcard.Contains("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                result[contactId] = vcard;
            }
        }

        return result;
    }

    /// <summary>Samsung, Google and stock account types, mapped to what people call them.</summary>
    public static ContactAccountKind AccountKind(string accountType) => accountType switch
    {
        "com.google" => ContactAccountKind.Google,
        "vnd.sec.contact.phone" or "local" or "com.android.localphone" or "Local Phone Account" => ContactAccountKind.Phone,
        "vnd.sec.contact.sim" or "com.android.sim" or "SIM" => ContactAccountKind.Sim1,
        "vnd.sec.contact.sim2" => ContactAccountKind.Sim2,
        "com.whatsapp" or "com.whatsapp.w4b" => ContactAccountKind.WhatsApp,
        _ => ContactAccountKind.Other,
    };

    /// <summary>
    /// One .vcf file from single vCards, each ending in CRLF (as the vCard standard and importers expect).
    /// </summary>
    public static string JoinVcards(IEnumerable<string> vcards)
    {
        ArgumentNullException.ThrowIfNull(vcards);
        var file = new StringBuilder();
        foreach (var vcard in vcards)
        {
            var text = vcard.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\n');
            file.Append(text.Replace("\n", "\r\n", StringComparison.Ordinal)).Append("\r\n");
        }

        return file.ToString();
    }

    /// <summary>
    /// Apps that import vCards, from <c>cmd package query-activities</c> ("1 activities found:"). Unknown output
    /// (older Android) counts as one: then we just try.
    /// </summary>
    public static int CountImporters(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("No activities found", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
            if (space > 0 && trimmed.EndsWith("activities found:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(trimmed.AsSpan(0, space), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count))
            {
                return count;
            }
        }

        return 1;
    }

    /// <summary>How many contacts a .vcf holds; 0 when it isn't a vCard file at all.</summary>
    public static int CountVcards(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var count = 0;
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim().Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }

        return count;
    }

    private static string? Text(JsonElement row, string name)
        => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static List<ContactValue> Values(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var values = new List<ContactValue>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && Text(item, "v") is { } value)
            {
                var type = item.TryGetProperty("t", out var t) && t.TryGetInt32(out var number) ? number : 0;
                values.Add(new ContactValue(value, type, Text(item, "l")));
            }
        }

        return values;
    }
}
