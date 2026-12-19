using System.Globalization;
using System.Text.RegularExpressions;

namespace DroidDeviceStudio.Core.Location;

/// <summary>A position in degrees (WGS 84), as maps and GPS use it.</summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    public bool IsValid => Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180 && !(Latitude == 0 && Longitude == 0);

    /// <summary>"52.516275, 13.377704": the form maps understand, always with a dot.</summary>
    public string ToInvariantString()
        => Latitude.ToString("0.######", CultureInfo.InvariantCulture) + ", " + Longitude.ToString("0.######", CultureInfo.InvariantCulture);

    public override string ToString() => ToInvariantString();
}

/// <summary>
/// Reads what users paste: plain coordinates ("52.5163, 13.3777", "52,5163 13,3777", "52°30'58.6"N 13°22'39.7"E"),
/// links from Google Maps, OpenStreetMap, Apple Maps and Bing, and geo: URIs. Place names need a search service and are
/// not supported (no third-party service without the user's consent).
/// </summary>
public static partial class GeoInput
{
    public static GeoPoint? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // "+" is a space in links ("?q=52.5,+13.3").
        var input = Uri.UnescapeDataString(text.Trim()).Replace('+', ' ');
        foreach (var candidate in Candidates(input))
        {
            if (candidate is { IsValid: true } point)
            {
                return point;
            }
        }

        return null;
    }

    private static IEnumerable<GeoPoint?> Candidates(string input)
    {
        // Google Maps: the pin ("!3d52.5!4d13.3") is more exact than the view ("@52.5,13.3,17z").
        yield return Pair(GooglePin().Match(input));
        yield return Pair(QueryPair().Match(input));            // ?q=52.5,13.3  ll= / sll= / center= / query= / daddr=
        yield return Pair(GoogleView().Match(input));
        yield return Pair(OsmMarker().Match(input));            // ?mlat=52.5&mlon=13.3 (the marker, not the view)
        yield return Pair(OsmHash().Match(input));              // openstreetmap.org/#map=17/52.5/13.3
        yield return Pair(BingCp().Match(input));               // bing.com/maps?cp=52.5~13.3
        yield return Pair(GeoUri().Match(input));               // geo:52.5,13.3
        yield return Dms(input);
        yield return Plain(input);
    }

    private static GeoPoint? Pair(Match match)
        => match.Success && Number(match.Groups["lat"].Value) is { } lat && Number(match.Groups["lon"].Value) is { } lon ? new GeoPoint(lat, lon) : null;

    /// <summary>Two plain numbers: with a dot ("52.5, 13.3") or a decimal comma ("52,5; 13,3" / "52,5 13,3").</summary>
    private static GeoPoint? Plain(string input)
    {
        var dot = PlainDot().Match(input);
        if (dot.Success)
        {
            return Pair(dot);
        }

        var comma = PlainComma().Match(input);
        return comma.Success ? Pair(comma) : null;
    }

    private static GeoPoint? Dms(string input)
    {
        var matches = DmsPart().Matches(input);
        if (matches.Count != 2)
        {
            return null;
        }

        double? lat = null;
        double? lon = null;
        foreach (Match part in matches)
        {
            var value = (Number(part.Groups["d"].Value) ?? 0)
                + ((Number(part.Groups["m"].Value) ?? 0) / 60)
                + ((Number(part.Groups["s"].Value) ?? 0) / 3600);
            switch (char.ToUpperInvariant(part.Groups["h"].Value[0]))
            {
                case 'N': lat = value; break;
                case 'S': lat = -value; break;
                case 'E' or 'O': lon = value; break;
                case 'W': lon = -value; break;
            }
        }

        return lat is { } a && lon is { } b ? new GeoPoint(a, b) : null;
    }

    private static double? Number(string text)
        => text.Length > 0 && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private const string Num = @"-?\d{1,3}(?:\.\d+)?";

    [GeneratedRegex(@"!3d(?<lat>" + Num + @")!4d(?<lon>" + Num + ")")]
    private static partial Regex GooglePin();

    [GeneratedRegex(@"[?&](?:q|ll|sll|center|query|daddr|destination)=(?:loc:)?\s*(?<lat>" + Num + @")\s*,\s*(?<lon>" + Num + ")")]
    private static partial Regex QueryPair();

    [GeneratedRegex(@"@(?<lat>" + Num + "),(?<lon>" + Num + ")")]
    private static partial Regex GoogleView();

    [GeneratedRegex(@"#map=\d+(?:\.\d+)?/(?<lat>" + Num + ")/(?<lon>" + Num + ")")]
    private static partial Regex OsmHash();

    [GeneratedRegex(@"[?&]mlat=(?<lat>" + Num + @")&mlon=(?<lon>" + Num + ")")]
    private static partial Regex OsmMarker();

    [GeneratedRegex(@"[?&]cp=(?<lat>" + Num + ")~(?<lon>" + Num + ")")]
    private static partial Regex BingCp();

    [GeneratedRegex(@"^geo:(?<lat>" + Num + "),(?<lon>" + Num + ")", RegexOptions.IgnoreCase)]
    private static partial Regex GeoUri();

    [GeneratedRegex(@"^\(?\s*(?<lat>" + Num + @")\s*[,;\s]\s*(?<lon>" + Num + @")\s*\)?$")]
    private static partial Regex PlainDot();

    [GeneratedRegex(@"^(?<lat>-?\d{1,3}(?:,\d+)?)\s*(?:;\s*|\s+)(?<lon>-?\d{1,3}(?:,\d+)?)$")]
    private static partial Regex PlainComma();

    // 52°30'58.6"N, 52° 30′ 58,6″ N, 13°22'39.7"E (O for "Ost").
    [GeneratedRegex(@"(?<d>\d{1,3}(?:[.,]\d+)?)\s*°\s*(?:(?<m>\d{1,2}(?:[.,]\d+)?)\s*['′’]\s*)?(?:(?<s>\d{1,2}(?:[.,]\d+)?)\s*(?:""|″|”|''|′′)\s*)?(?<h>[NSEWOnsewo])\b")]
    private static partial Regex DmsPart();
}

/// <summary>Why the phone refused the virtual location.</summary>
public enum MockLocationError
{
    None,

    /// <summary>The companion isn't the "mock location app" (switched off in the developer options, or appops failed).</summary>
    NotAllowed,

    /// <summary>The service didn't report back (started, but gone right away, e.g. blocked by the vendor).</summary>
    NotStarted,

    Failed,
}

/// <summary>What the companion reports: on with a position, or off (with the reason if it refused).</summary>
public sealed record MockLocationState(bool Active, GeoPoint? Point, MockLocationError Error)
{
    public static readonly MockLocationState Off = new(false, null, MockLocationError.None);
}
