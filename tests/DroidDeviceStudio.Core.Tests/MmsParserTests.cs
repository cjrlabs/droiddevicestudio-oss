using System.Xml.Linq;
using DroidDeviceStudio.Core.Messages;

namespace DroidDeviceStudio.Core.Tests;

public class MmsParserTests
{
    // Shape from a Z Flip4 (Android 16): dates in seconds, a group text MMS (from + to + cc), and a sent picture MMS
    // with layout (SMIL), text and image. Numbers and texts made up.
    private const string Mms = """
        Row: 0 _id=12, thread_id=7, date=1764770000, date_sent=1764769990, msg_box=1, m_type=132, read=0, sub_id=1, ct_t=application/vnd.wap.multipart.related, m_id=abc@mms, tr_id=T1, m_size=0, sub=NULL
        Row: 1 _id=13, thread_id=8, date=1764780000, date_sent=0, msg_box=2, m_type=128, read=1, sub_id=NULL, ct_t=application/vnd.wap.multipart.related, m_id=NULL, tr_id=NULL, m_size=48211, sub=Urlaub, Tag 1
        """;

    private const string Parts = "Row: 0 _id=1, mid=2047483647, seq=0, ct=NULL, chset=NULL, cd=NULL, fn=NULL, cid=NULL, cl=NULL, name=NULL, text=NULL\n"
        + "Row: 1 _id=14, mid=12, seq=0, ct=text/plain, chset=106, cd=NULL, fn=NULL, cid=<text_0>, cl=text_0.txt, name=NULL, text=Hallo zusammen,\n"
        + "zweite Zeile\n"
        + "Row: 2 _id=20, mid=13, seq=-1, ct=application/smil, chset=NULL, cd=NULL, fn=NULL, cid=<smil>, cl=smil.xml, name=NULL, text=<smil><body/></smil>\n"
        + "Row: 3 _id=22, mid=13, seq=1, ct=text/plain, chset=106, cd=NULL, fn=NULL, cid=<text_0>, cl=text_0.txt, name=NULL, text=Schau mal\n"
        + "Row: 4 _id=21, mid=13, seq=0, ct=image/jpeg, chset=NULL, cd=NULL, fn=NULL, cid=<img>, cl=NULL, name=IMG_0001.jpg, text=NULL\n"
        + "Row: 5 _id=23, mid=13, seq=2, ct=video/mp4, chset=NULL, cd=NULL, fn=NULL, cid=NULL, cl=NULL, name=NULL, text=NULL\n";

    private const string Addresses = """
        Row: 0 msg_id=12, type=130, charset=106, address=+491701111111
        Row: 1 msg_id=12, type=137, charset=106, address=+491512222222
        Row: 2 msg_id=12, type=151, charset=106, address=+491603333333
        Row: 0 msg_id=13, type=137, charset=106, address=insert-address-token
        Row: 1 msg_id=13, type=151, charset=106, address=+491512222222
        """;

    [Fact]
    public void Mms_with_text_layout_and_attachments()
    {
        var mms = MessageParsers.ParseMms(Mms, Parts, Addresses);

        Assert.Equal([13L, 12L], mms.Select(m => m.Id)); // newest first
        var group = mms[1];
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1764770000), group.Date);
        Assert.Equal(MmsBox.Inbox, group.Box);
        Assert.False(group.IsSent);
        Assert.False(group.Read);
        Assert.Equal("Hallo zusammen,\nzweite Zeile", group.Body);
        Assert.Equal("+491512222222", group.Sender);
        Assert.Equal(["+491512222222"], group.OtherAddresses);
        Assert.Empty(group.Attachments);

        var picture = mms[0];
        Assert.True(picture.IsSent);
        Assert.Null(picture.DateSent);
        Assert.Equal("Schau mal", picture.Body);
        Assert.Equal("Urlaub, Tag 1", picture.Subject);
        Assert.Equal([21L, 23L], picture.Attachments.Select(p => p.Id)); // layout and text are no attachments
        Assert.True(picture.Attachments[0].IsImage);
        Assert.Equal(("IMG_0001.jpg", "attachment-23.mp4"), (picture.Attachments[0].DisplayName, picture.Attachments[1].DisplayName));
        Assert.Null(picture.Sender);
        Assert.Equal(["+491512222222"], picture.OtherAddresses);
        Assert.Equal(48211, picture.Size);
    }

    [Fact]
    public void Body_falls_back_to_the_subject()
    {
        const string mms = "Row: 0 _id=5, thread_id=1, date=1764770000, date_sent=0, msg_box=1, m_type=132, read=1, sub_id=1, ct_t=NULL, m_id=NULL, tr_id=NULL, m_size=NULL, sub=Nur Betreff";

        Assert.Equal("Nur Betreff", Assert.Single(MessageParsers.ParseMms(mms, "", "")).Body);
    }

    [Fact]
    public void Thread_participants_from_canonical_addresses()
    {
        const string threads = """
            Row: 0 _id=7, recipient_ids=3 5
            Row: 1 _id=8, recipient_ids=3
            Row: 2 _id=9, recipient_ids=99
            """;
        const string canonical = """
            Row: 0 _id=3, address=+491512222222
            Row: 1 _id=5, address=+491701111111
            """;

        var participants = MessageParsers.ParseThreadParticipants(threads, canonical);

        Assert.Equal(["+491512222222", "+491701111111"], participants[7]);
        Assert.Equal(["+491512222222"], participants[8]);
        Assert.Empty(participants[9]);
    }

    [Fact]
    public void Per_message_address_command_lists_the_ids()
        => Assert.Equal(
            "for i in 3 12; do content query --uri content://mms/$i/addr --projection msg_id:type:charset:address; done",
            MessageParsers.MmsAddressesPerMessageCommand([3, 12]));

    [Fact]
    public void Backup_holds_sms_and_mms_in_date_order_with_attachment_data()
    {
        var mms = MessageParsers.ParseMms(Mms, Parts, Addresses);
        var sms = new[] { new SmsMessage(1, 7, "+491512222222", DateTimeOffset.FromUnixTimeSeconds(1764775000),SmsKind.Received, true, 1, "Dazwischen") };
        var image = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };

        var xml = MessageParsers.MessagesBackupXml(
            sms, mms,
            a => a == "+491512222222" ? "Anna" : a == "+491701111111" ? "Ben" : null,
            t => t == 7 ? ["+491512222222", "+491701111111"] : null,
            id => id == 21 ? image : null,
            DateTimeOffset.UnixEpoch);
        var root = XDocument.Parse(xml).Root!;

        Assert.Equal("3", (string?)root.Attribute("count"));
        Assert.Equal(["mms", "sms", "mms"], root.Elements().Select(e => e.Name.LocalName));

        var group = root.Elements().First();
        Assert.Equal("1764770000000", (string?)group.Attribute("date")); // milliseconds, like SMS
        Assert.Equal("+491512222222~+491701111111", (string?)group.Attribute("address"));
        Assert.Equal("Anna, Ben", (string?)group.Attribute("contact_name"));
        Assert.Equal("1", (string?)group.Attribute("text_only"));
        Assert.Equal("Hallo zusammen,\nzweite Zeile", (string?)group.Element("parts")!.Elements("part").Last().Attribute("text"));
        Assert.Equal(3, group.Element("addrs")!.Elements("addr").Count());

        var picture = root.Elements().Last();
        Assert.Equal("+491512222222", (string?)picture.Attribute("address")); // no thread list: from the MMS itself
        Assert.Equal(("0", "2", "Urlaub, Tag 1"), ((string?)picture.Attribute("text_only"), (string?)picture.Attribute("msg_box"), (string?)picture.Attribute("sub")));
        var parts = picture.Element("parts")!.Elements("part").ToList();
        Assert.Equal(4, parts.Count);
        Assert.Equal(Convert.ToBase64String(image), (string?)parts.Single(p => (string?)p.Attribute("ct") == "image/jpeg").Attribute("data"));
        Assert.Null(parts.Single(p => (string?)p.Attribute("ct") == "video/mp4").Attribute("data")); // couldn't be read
        Assert.Null(parts.Single(p => (string?)p.Attribute("ct") == "text/plain").Attribute("data"));
    }
}
