using System.Xml.Linq;
using DroidDeviceStudio.Core.Messages;

namespace DroidDeviceStudio.Core.Tests;

public class MessageParserTests
{
    // Shape from a Z Flip4 (Android 16); numbers and texts made up. Row 1 has line breaks and text that looks like
    // columns, row 2 comes from a sender name, row 3 has no body.
    private const string Sms = "Row: 0 _id=17, thread_id=3, address=+491511234567, date=1764770000000, type=1, read=1, sub_id=1, body=Hallo, wie geht's?\r\n"
        + "Row: 1 _id=18, thread_id=3, address=+491511234567, date=1764780000000, type=2, read=1, sub_id=3, body=Zeile 1\r\n"
        + "Zeile 2, type=5, read=0\r\n"
        + "\r\n"
        + "Row: 9 im Text\r\n"
        + "Row: 2 _id=19, thread_id=4, address=DHL, date=1764790000000, type=1, read=0, sub_id=1, body=Ihr Paket kommt heute.\r\n"
        + "Row: 3 _id=20, thread_id=5, address=NULL, date=1764700000000, type=3, read=1, sub_id=NULL, body=NULL\r\n";

    [Fact]
    public void Sms_with_line_breaks_commas_and_missing_values()
    {
        var messages = MessageParsers.ParseSms(Sms);

        Assert.Equal([19L, 18L, 17L, 20L], messages.Select(m => m.Id)); // newest first
        var multi = messages[1];
        Assert.Equal("Zeile 1\nZeile 2, type=5, read=0\n\nRow: 9 im Text", multi.Body);
        Assert.Equal(SmsKind.Sent, multi.Kind);
        Assert.Equal(3, multi.SubscriptionId);
        Assert.Equal("Hallo, wie geht's?", messages[2].Body);
        Assert.False(messages[0].Read);
        Assert.Equal("DHL", messages[0].Address);
        Assert.Equal(("", "", SmsKind.Draft, (long?)null), (messages[3].Address, messages[3].Body, messages[3].Kind, messages[3].SubscriptionId));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1764770000000), messages[2].Date);
    }

    [Fact]
    public void Calls_with_names_and_durations()
    {
        const string output = """
            Row: 0 _id=1, number=+491511234567, date=1764770000000, duration=380, type=2, presentation=1, subscription_id=8949000000000000001, name=Anna, Beispiel
            Row: 1 _id=2, number=, date=1764780000000, duration=0, type=3, presentation=2, subscription_id=NULL, name=NULL
            Row: 2 _id=3, number=0301234567, date=1764790000000, duration=0, type=99, presentation=1, subscription_id=1, name=
            """;

        var calls = MessageParsers.ParseCalls(output);

        Assert.Equal([3L, 2L, 1L], calls.Select(c => c.Id));
        Assert.Equal(TimeSpan.FromSeconds(380), calls[2].Duration);
        Assert.Equal("Anna, Beispiel", calls[2].Name);
        Assert.Equal(CallKind.Outgoing, calls[2].Kind);
        Assert.Equal((CallKind.Missed, 2, "", (string?)null), (calls[1].Kind, calls[1].Presentation, calls[1].Number, calls[1].Name));
        Assert.Equal(CallKind.Incoming, calls[0].Kind); // unknown type
    }

    [Theory]
    [InlineData("+49 151 1234567", "511234567")]
    [InlineData("0151 1234567", "511234567")]
    [InlineData("(030) 123-4567", "301234567")]
    [InlineData("22222", "22222")]
    [InlineData("DHL", "DHL")]
    [InlineData("  ", null)]
    public void Number_keys_match_across_formats(string number, string? key) => Assert.Equal(key, MessageParsers.NumberKey(number));

    [Fact]
    public void Contact_names_by_number()
    {
        const string output = """
            Row: 0 data1=+49 151 1234567, display_name=Müller, Jörg
            Row: 1 data1=0151 1234567, display_name=Duplicate
            Row: 2 data1=NULL, display_name=Nobody
            """;

        var names = MessageParsers.ParseContactPhones(output);

        Assert.Equal("Müller, Jörg", names[MessageParsers.NumberKey("01511234567")!]);
        Assert.Single(names);
    }

    [Fact]
    public void Sms_backup_is_sms_backup_and_restore_xml()
    {
        var messages = MessageParsers.ParseSms(Sms);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1764800000000);

        var xml = MessageParsers.MessagesBackupXml(messages, [], a => a == "DHL" ? "DHL Paket" : null, _ => null, _ => null, now);
        var root = XDocument.Parse(xml).Root!;

        Assert.StartsWith("<?xml version='1.0' encoding='UTF-8' standalone='yes' ?>", xml, StringComparison.Ordinal);
        Assert.Equal("smses", root.Name.LocalName);
        Assert.Equal("4", (string?)root.Attribute("count"));
        var sms = root.Elements("sms").ToList();
        Assert.Equal(["1764700000000", "1764770000000", "1764780000000", "1764790000000"], sms.Select(s => (string?)s.Attribute("date"))); // oldest first
        Assert.Equal("Zeile 1\nZeile 2, type=5, read=0\n\nRow: 9 im Text", (string?)sms[2].Attribute("body"));
        Assert.Equal("2", (string?)sms[2].Attribute("type"));
        Assert.Equal("DHL Paket", (string?)sms[3].Attribute("contact_name"));
        Assert.Equal("(Unknown)", (string?)sms[1].Attribute("contact_name"));
        Assert.Equal("-1", (string?)sms[0].Attribute("sub_id"));
    }

    [Fact]
    public void Calls_backup_prefers_the_stored_name()
    {
        var calls = new[] { new CallEntry(1, "+491511234567", DateTimeOffset.FromUnixTimeMilliseconds(1764770000000), TimeSpan.FromSeconds(20), CallKind.Incoming, 1, "1", "Anna") };

        var root = XDocument.Parse(MessageParsers.CallsBackupXml(calls, _ => "Other", DateTimeOffset.UnixEpoch)).Root!;
        var call = Assert.Single(root.Elements("call"));

        Assert.Equal(("calls", "20", "1", "Anna"), (root.Name.LocalName, (string?)call.Attribute("duration"), (string?)call.Attribute("type"), (string?)call.Attribute("contact_name")));
    }
}
