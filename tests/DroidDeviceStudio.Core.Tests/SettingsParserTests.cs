using DroidDeviceStudio.Core.Settings;

namespace DroidDeviceStudio.Core.Tests;

public sealed class SettingsParserTests
{
    // Shape of the read command's output on the Z Flip4 (Android 16); Wi-Fi names made up.
    private const string Output = """
        ringtone=content://media/internal/audio/media/99?title=Asteroid&canonical=1
        ringtone2=content://media/internal/audio/media/100?title=Galaxy%20Bells&canonical=1
        notification=content://media/internal/audio/media/53?title=Spaceline&canonical=1
        alarm=content://media/internal/audio/media/108
        volumeRing=[V] volume is 11 in range [0..15]
        volumeMedia=[V] volume is 5 in range [0..15]
        volumeAlarm=[V] volume is 11 in range [1..15]
        volumeNotification=
        vibrateWhenRinging=0
        haptic=1
        touchSounds=0
        dialpadTones=1
        lockSounds=1
        screenTimeout=300000
        autoBrightness=1
        autoRotate=0
        fontScale=1.0
        timeFormat=null
        autoTime=1
        autoTimeZone=1
        unknownKey=7
        dds-wifi
        Network Id      SSID                         Security type
        0               Home Net 5G                  wpa2-psk
        1               Cafe                         open
        2               Home Net 5G                  wpa3-sae
        """;

    [Fact]
    public void Reads_values_tones_volumes_and_wifi()
    {
        var (values, wifi) = SettingsParsers.ParseRead(Output);
        Assert.False(values.ContainsKey("unknownKey"));
        var saved = SettingsParsers.ToSaved(values);

        Assert.Equal("Asteroid", saved.Single(s => s.Id == "ringtone").Value);
        Assert.Equal("Galaxy Bells", saved.Single(s => s.Id == "ringtone2").Value);
        Assert.DoesNotContain(saved, s => s.Id == "alarm"); // URI without title: not saved by the parser alone
        Assert.Equal(new SavedSetting("volumeRing", "11", 15), saved.Single(s => s.Id == "volumeRing"));
        Assert.DoesNotContain(saved, s => s.Id == "volumeNotification");
        Assert.DoesNotContain(saved, s => s.Id == "timeFormat");
        Assert.Equal("300000", saved.Single(s => s.Id == "screenTimeout").Value);

        Assert.Equal([new WifiNetwork("Home Net 5G", "wpa2-psk"), new WifiNetwork("Cafe", "open")], wifi);
    }

    [Theory]
    [InlineData(11, 15, 0, 15, 11)]
    [InlineData(11, 15, 0, 7, 5)]
    [InlineData(15, 15, 1, 25, 25)]
    [InlineData(0, 15, 1, 15, 1)]
    public void Volumes_keep_their_share_of_the_range(int level, int savedMax, int min, int max, int expected)
        => Assert.Equal(expected, SettingsParsers.ScaleVolume(level, savedMax, min, max));

    [Fact]
    public void Tones_by_title()
    {
        Assert.Equal(("external", 12L, "Mein Ton"), SettingsParsers.ParseTone("content://media/external/audio/media/12?title=Mein%20Ton"));
        Assert.Null(SettingsParsers.ParseTone("null"));
        var list = SettingsParsers.ParseToneList("Row: 0 _id=99, title=Asteroid\nRow: 1 _id=100, title=Galaxy Bells\nRow: 2 _id=7, title=Asteroid\n");
        Assert.Equal(99L, list["Asteroid"]);
        Assert.Equal("content://media/internal/audio/media/100?title=Galaxy%20Bells&canonical=1", SettingsParsers.ToneUri("internal", 100, "Galaxy Bells"));
    }

    [Fact]
    public void Missing_settings_are_left_alone()
    {
        Assert.True(SettingsCatalog.Find("ringtone2")!.IsMissing("null"));
        Assert.False(SettingsCatalog.Find("ringtone")!.IsMissing("null"));
        Assert.True(SettingsCatalog.Find("haptic")!.IsMissing("null"));
        Assert.Equal("settings put system font_scale '1.15'", SettingsParsers.PutCommand(SettingsCatalog.Find("fontScale")!, "1.15"));
    }
}
