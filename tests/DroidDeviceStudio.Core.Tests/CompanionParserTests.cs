using DroidDeviceStudio.Core.Companion;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Location;

namespace DroidDeviceStudio.Core.Tests;

public class CompanionParserTests
{
    [Fact]
    public void Info_from_the_provider()
    {
        var info = CompanionParsers.ParseInfo("Row: 0 json={\"protocol\":1,\"versionCode\":1,\"sdk\":37}\n");

        Assert.Equal(new CompanionInfo(1, 1, 37), info);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Error while accessing provider:com.cjrlabs.dds.companion\njava.lang.SecurityException: Permission Denial\n")]
    [InlineData("No result found.\n")]
    [InlineData("Row: 0 json={\"versionCode\":1}\n")]
    public void Info_missing_or_unreadable(string output)
    {
        Assert.Null(CompanionParsers.ParseInfo(output));
    }

    [Fact]
    public void Labels_may_contain_commas_quotes_and_umlauts()
    {
        // Real rows from a Pixel 7 plus made-up labels with the characters that break naive parsing.
        const string output = """
            Row: 0 json={"p":"com.google.android.youtube","l":"YouTube"}
            Row: 1 json={"p":"com.example.a","l":"Rechner, Notizen & \"Mehr\""}
            Row: 2 json={"p":"com.example.b","l":"Größe ändern"}
            Row: 3 json={"p":"com.example.c","l":"  "}
            Row: 4 json={"l":"no package"}
            Row: 5 json={"p":"com.example.d","l":"Broken
            """;

        var apps = CompanionParsers.ParseApps(output).ToDictionary(a => a.PackageName, a => a.Label);

        Assert.Equal(4, apps.Count);
        Assert.Equal("YouTube", apps["com.google.android.youtube"]);
        Assert.Equal("Rechner, Notizen & \"Mehr\"", apps["com.example.a"]);
        Assert.Equal("Größe ändern", apps["com.example.b"]);
        Assert.Equal("com.example.c", apps["com.example.c"]); // blank label → package name
    }

    [Fact]
    public void Icons_are_decoded_and_broken_ones_dropped()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var output = $"Row: 0 json={{\"p\":\"com.x\",\"l\":\"X\",\"i\":\"{Convert.ToBase64String(png)}\"}}\n"
                     + "Row: 1 json={\"p\":\"com.y\",\"l\":\"Y\",\"i\":\"not base64!\"}\n";

        var apps = CompanionParsers.ParseApps(output);

        Assert.Equal(png, apps[0].IconPng);
        Assert.Null(apps[1].IconPng);
        Assert.Equal("Y", apps[1].Label);
    }

    [Fact]
    public void Thumbnails_by_id()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 1 };
        var output = $"Row: 0 json={{\"id\":1000001521,\"t\":\"{Convert.ToBase64String(jpeg)}\"}}\n"
                     + "Row: 1 json={\"id\":5,\"t\":\"%%%\"}\n"
                     + "Row: 2 json={\"t\":\"AAAA\"}\n";

        var thumbnails = CompanionParsers.ParseThumbnails(output);

        Assert.Equal(jpeg, Assert.Single(thumbnails).Value);
        Assert.True(thumbnails.ContainsKey(1000001521));
    }

    [Theory]
    [InlineData("package:com.cjrlabs.dds.companion versionCode:3\n", 3L)]
    [InlineData("package:com.cjrlabs.dds.companion.other versionCode:9\npackage:com.cjrlabs.dds.companion versionCode:2\r\n", 2L)]
    [InlineData("", null)]
    [InlineData("package:com.cjrlabs.dds.companion.other versionCode:9\n", null)]
    public void Installed_version(string output, long? expected)
    {
        Assert.Equal(expected, CompanionParsers.ParseInstalledVersion(output));
    }

    [Fact]
    public void Location_on_with_position()
    {
        var state = CompanionParsers.ParseLocation("Row: 0 json={\"active\":true,\"lat\":52.516275,\"lon\":13.377704}");

        Assert.True(state.Active);
        Assert.Equal(new GeoPoint(52.516275, 13.377704), state.Point);
        Assert.Equal(MockLocationError.None, state.Error);
    }

    [Theory]
    [InlineData("Row: 0 json={\"active\":false}", MockLocationError.None)]
    [InlineData("Row: 0 json={\"active\":false,\"error\":\"not_allowed\",\"detail\":\"x\"}", MockLocationError.NotAllowed)]
    [InlineData("Row: 0 json={\"active\":false,\"error\":\"invalid\"}", MockLocationError.Failed)]
    [InlineData("Error while accessing provider:com.cjrlabs.dds.companion", MockLocationError.Failed)]
    public void Location_off(string output, MockLocationError error)
    {
        var state = CompanionParsers.ParseLocation(output);

        Assert.False(state.Active);
        Assert.Null(state.Point);
        Assert.Equal(error, state.Error);
    }

    [Theory]
    [InlineData("Result: Bundle[{json={\"ok\":true}}]", WipeOutcome.Started)]
    [InlineData("Result: Bundle[{json={\"ok\":false,\"error\":\"not_allowed\",\"detail\":\"Calling identity is not authorized\"}}]", WipeOutcome.NotAllowed)]
    [InlineData("Result: Bundle[{json={\"ok\":false,\"error\":\"not_admin\"}}]", WipeOutcome.NotAllowed)]
    [InlineData("Result: Bundle[{json={\"ok\":false,\"error\":\"unconfirmed\"}}]", WipeOutcome.Failed)]
    [InlineData("Error while accessing provider:com.cjrlabs.dds.companion java.lang.IllegalArgumentException: Unknown method wipe", WipeOutcome.Failed)]
    [InlineData("", WipeOutcome.Failed)]
    public void Wipe_answers(string output, WipeOutcome outcome) => Assert.Equal(outcome, CompanionParsers.ParseWipe(output));

    [Fact]
    public void Call_command_quotes_method_and_argument()
        => Assert.Equal("content call --uri 'content://com.cjrlabs.dds.companion' --method 'wipe' --arg 'erase-everything'",
            CompanionParsers.CallCommand("wipe", "erase-everything"));

    [Fact]
    public void Call_result_reads_the_json()
    {
        var json = CompanionParsers.ReadCallResult("Result: Bundle[{json={\"admin\":true}}]");

        Assert.NotNull(json);
        Assert.True(json.Value.GetProperty("admin").GetBoolean());
    }
}
