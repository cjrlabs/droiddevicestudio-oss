using DroidDeviceStudio.Core.Companion;
using DroidDeviceStudio.Core.Contacts;

namespace DroidDeviceStudio.Core.Tests;

public class ContactParserTests
{
    // Shape from a Z Flip4 (companion 3); names and numbers made up.
    private const string Rows = """
        Row: 0 json={"id":12,"n":"Anna Beispiel","s":true,"ph":true,"p":[{"v":"+49 151 1234567","t":2},{"v":"030 123","t":0,"l":"Ferienhaus"}],"e":[{"v":"anna@example.com","t":1}],"a":["com.google","com.whatsapp.w4b"],"o":"Beispiel GmbH"}
        Row: 1 json={"id":13,"n":"Müller, Jörg \"Jo\"","s":false,"ph":false,"p":[],"e":[],"a":["vnd.sec.contact.sim2"]}
        Row: 2 json={"n":"no id"}
        Row: 3 json={"id":14,"n":"","s":false,"ph":false,"p":[{"t":2}],"e":[],"a":[]}
        """;

    [Fact]
    public void Contacts_with_values_labels_and_accounts()
    {
        var contacts = ContactParsers.ParseContacts(CompanionParsers.ReadRows(Rows));

        Assert.Equal([12L, 13L, 14L], contacts.Select(c => c.Id));
        var anna = contacts[0];
        Assert.True(anna.Starred);
        Assert.True(anna.HasPhoto);
        Assert.Equal("Beispiel GmbH", anna.Organization);
        Assert.Equal([new ContactValue("+49 151 1234567", 2, null), new ContactValue("030 123", 0, "Ferienhaus")], anna.Phones);
        Assert.Equal("anna@example.com", Assert.Single(anna.Emails).Value);
        Assert.Equal(["com.google", "com.whatsapp.w4b"], anna.Accounts);

        Assert.Equal("Müller, Jörg \"Jo\"", contacts[1].Name);
        Assert.Empty(contacts[2].Phones); // a value without text is dropped
    }

    [Theory]
    [InlineData("com.google", ContactAccountKind.Google)]
    [InlineData("vnd.sec.contact.phone", ContactAccountKind.Phone)]
    [InlineData("local", ContactAccountKind.Phone)]
    [InlineData("vnd.sec.contact.sim", ContactAccountKind.Sim1)]
    [InlineData("vnd.sec.contact.sim2", ContactAccountKind.Sim2)]
    [InlineData("com.whatsapp.w4b", ContactAccountKind.WhatsApp)]
    [InlineData("com.google.android.apps.tachyon", ContactAccountKind.Other)]
    public void Account_kinds(string type, ContactAccountKind expected) => Assert.Equal(expected, ContactParsers.AccountKind(type));

    [Fact]
    public void Vcards_by_id_and_joined_with_crlf()
    {
        const string output = """
            Row: 0 json={"id":12,"v":"BEGIN:VCARD\nVERSION:2.1\nFN:A\nEND:VCARD\n"}
            Row: 1 json={"id":13,"v":"not a card"}
            """;

        var vcards = ContactParsers.ParseVcards(CompanionParsers.ReadRows(output));
        var file = ContactParsers.JoinVcards([vcards[12], "BEGIN:VCARD\r\nFN:B\r\nEND:VCARD"]);

        Assert.Single(vcards);
        Assert.Equal("BEGIN:VCARD\r\nVERSION:2.1\r\nFN:A\r\nEND:VCARD\r\nBEGIN:VCARD\r\nFN:B\r\nEND:VCARD\r\n", file);
        Assert.Equal(2, ContactParsers.CountVcards(file));
        Assert.Equal(0, ContactParsers.CountVcards("hello"));
    }

    [Theory]
    [InlineData("1 activities found:\n  Activity #0:\n", 1)]
    [InlineData("No activities found\n", 0)]
    [InlineData("0 activities found:\n", 0)]
    [InlineData("Unknown command: query-activities\n", 1)]
    public void Importers(string output, int expected) => Assert.Equal(expected, ContactParsers.CountImporters(output));
}
