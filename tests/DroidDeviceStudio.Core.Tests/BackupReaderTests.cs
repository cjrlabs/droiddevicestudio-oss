using System.Text;
using DroidDeviceStudio.Core.BackupContent;
using DroidDeviceStudio.Core.Messages;

namespace DroidDeviceStudio.Core.Tests;

public sealed class BackupReaderTests
{
    [Fact]
    public void Vcards_from_androids_export()
    {
        // vCard 2.1 as Android writes it: umlauts quoted-printable, a long value continued with "=" at the line end.
        const string vcf = "BEGIN:VCARD\r\nVERSION:2.1\r\nN;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:M=C3=BCller;J=C3=BCrgen;;;\r\n"
            + "FN;CHARSET=UTF-8;ENCODING=QUOTED-PRINTABLE:J=C3=BCrgen M=C3=BC=\r\nller\r\nTEL;CELL:+49 170 1234567\r\nTEL;HOME:030 123\r\n"
            + "EMAIL;HOME:j@example.org\r\nORG:Beispiel GmbH\r\nEND:VCARD\r\n"
            + "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;Anna;;;\r\nTEL;TYPE=CELL:0151 999\r\nEND:VCARD\r\n"
            + "BEGIN:VCARD\r\nVERSION:3.0\r\nTEL:112\r\nEND:VCARD\r\n";

        var contacts = BackupReaders.ReadVcards(vcf);

        Assert.Equal(["112", "Anna Doe", "Jürgen Müller"], contacts.Select(c => c.Name));
        var jürgen = contacts[2];
        Assert.Equal(["+49 170 1234567", "030 123"], jürgen.Phones);
        Assert.Equal("j@example.org", Assert.Single(jürgen.Emails));
        Assert.Equal("Beispiel GmbH", jürgen.Organization);
    }

    [Fact]
    public void Messages_and_calls_round_trip_through_the_backup_format()
    {
        var t = DateTimeOffset.FromUnixTimeSeconds(1764770000);
        var sms = new List<SmsMessage>
        {
            new(1, 1, "+491701234567", t, SmsKind.Received, true, null, "Hallo\nZeile 2"),
            new(2, 1, "+491701234567", t.AddMinutes(1), SmsKind.Sent, true, null, "Antwort"),
        };
        var xml = MessageParsers.MessagesBackupXml(sms, [], a => a == "+491701234567" ? "Jürgen" : null, _ => null, _ => null, t);

        var read = BackupReaders.ReadMessages(new MemoryStream(Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(2, read.Count);
        Assert.Equal(new BackupMessage("+491701234567", "Jürgen", t, false, "Hallo\nZeile 2", 0), read[0]);
        Assert.True(read[1].Sent);

        var calls = MessageParsers.CallsBackupXml([new CallEntry(1, "112", t, TimeSpan.FromSeconds(75), CallKind.Outgoing, 1, null, null)], _ => null, t);
        var call = Assert.Single(BackupReaders.ReadCalls(new MemoryStream(Encoding.UTF8.GetBytes(calls))));
        Assert.Equal(new BackupCall("112", null, t, TimeSpan.FromSeconds(75), CallKind.Outgoing), call);
    }

    [Fact]
    public void Mms_text_and_attachments()
    {
        const string xml = """
            <smses count="1"><mms date="1764770000000" msg_box="2" address="+4930~+4940" contact_name="A, B">
            <parts><part seq="-1" ct="application/smil" text="&lt;smil/&gt;" /><part seq="0" ct="text/plain" text="Bild!" /><part seq="1" ct="image/jpeg" text="null" data="AA==" /></parts>
            </mms></smses>
            """;

        var m = Assert.Single(BackupReaders.ReadMessages(new MemoryStream(Encoding.UTF8.GetBytes(xml))));

        Assert.Equal(("+4930~+4940", "A, B", true, "Bild!", 1), (m.Address, m.ContactName, m.Sent, m.Text, m.Attachments));
    }

    [Fact]
    public void Xml_with_a_dtd_is_refused()
    {
        const string xml = "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><smses><sms date=\"1\" body=\"&e;\"/></smses>";
        Assert.ThrowsAny<System.Xml.XmlException>(() => BackupReaders.ReadMessages(new MemoryStream(Encoding.UTF8.GetBytes(xml))));
    }
}
