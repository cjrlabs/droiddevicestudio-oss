using DroidDeviceStudio.Core.Location;

namespace DroidDeviceStudio.Core.Tests;

public class GeoInputTests
{
    [Theory]
    [InlineData("52.516275, 13.377704")]
    [InlineData("52.516275,13.377704")]
    [InlineData("52.516275 13.377704")]
    [InlineData("(52.516275, 13.377704)")]
    [InlineData("52,516275; 13,377704")]
    [InlineData("52,516275 13,377704")]
    [InlineData("geo:52.516275,13.377704?z=17")]
    [InlineData("https://www.google.com/maps/place/Brandenburger+Tor/@52.5162,13.3755,17z/data=!3m1!4b1!4m6!3m5!1s0x0:0x0!8m2!3d52.516275!4d13.377704")]
    [InlineData("https://www.google.com/maps/@52.516275,13.377704,17z")]
    [InlineData("https://maps.google.com/?q=52.516275,+13.377704")]
    [InlineData("https://www.google.com/maps/search/?api=1&query=52.516275%2C13.377704")]
    [InlineData("https://www.openstreetmap.org/#map=17/52.516275/13.377704")]
    [InlineData("https://www.openstreetmap.org/?mlat=52.516275&mlon=13.377704#map=17/52.5/13.3")]
    [InlineData("https://maps.apple.com/?ll=52.516275,13.377704&q=Brandenburger%20Tor")]
    [InlineData("https://www.bing.com/maps?cp=52.516275~13.377704&lvl=17")]
    public void Reads_the_brandenburg_gate(string input)
    {
        var point = GeoInput.Parse(input);

        Assert.NotNull(point);
        Assert.Equal(52.516275, point.Value.Latitude, 5);
        Assert.Equal(13.377704, point.Value.Longitude, 5);
    }

    [Theory]
    [InlineData("52°30'58.6\"N 13°22'39.7\"E", 52.516278, 13.377694)]
    [InlineData("52° 30′ 58,6″ N, 13° 22′ 39,7″ O", 52.516278, 13.377694)]
    [InlineData("33°52'S 151°12'E", -33.866667, 151.2)]
    [InlineData("40.689247, -74.044502", 40.689247, -74.044502)]
    public void Reads_degrees_minutes_seconds_and_signs(string input, double lat, double lon)
    {
        var point = GeoInput.Parse(input);

        Assert.NotNull(point);
        Assert.Equal(lat, point.Value.Latitude, 4);
        Assert.Equal(lon, point.Value.Longitude, 4);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Brandenburger Tor")]
    [InlineData("91.0, 13.0")]
    [InlineData("52.5, 181.0")]
    [InlineData("0, 0")]
    [InlineData("https://www.google.com/maps")]
    public void Rejects_what_is_no_position(string? input) => Assert.Null(GeoInput.Parse(input));

    [Fact]
    public void Writes_with_a_dot_in_every_language()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("52.516275, 13.377704", new GeoPoint(52.516275, 13.377704).ToInvariantString());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }
}
