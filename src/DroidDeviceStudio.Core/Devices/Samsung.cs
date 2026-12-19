namespace DroidDeviceStudio.Core.Devices;

/// <summary>Samsung-specific decoding. Every table only holds entries we could confirm.</summary>
public static class Samsung
{
    /// <summary>
    /// Color names per model series (model without the region letter) and color code.
    /// Codes are not unique across series, so never guess from another series.
    /// Add an entry only after checking a real device or Samsung's own product page.
    /// </summary>
    private static readonly Dictionary<string, Dictionary<string, string>> Colors = new(StringComparer.OrdinalIgnoreCase)
    {
        // Confirmed by the owner on a real device (2026-11-15).
        ["SM-F721"] = new(StringComparer.OrdinalIgnoreCase) { ["ZA"] = "Graphite" },
    };

    /// <summary>Sales code (CSC) → ISO 3166 country, or "EU" for the open European firmware.</summary>
    private static readonly Dictionary<string, string> SalesRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EUX"] = "EU", ["EUY"] = "EU",
        ["DBT"] = "DE", ["ATO"] = "AT", ["AUT"] = "CH", ["XEF"] = "FR", ["BTU"] = "GB", ["XEU"] = "GB",
        ["ITV"] = "IT", ["PHE"] = "ES", ["TPH"] = "PT", ["XEN"] = "NL", ["XEO"] = "PL", ["XEZ"] = "CZ",
        ["XEH"] = "HU", ["ROM"] = "RO", ["TUR"] = "TR", ["XAA"] = "US", ["XAC"] = "CA", ["INS"] = "IN",
        ["XSA"] = "AU", ["KOO"] = "KR", ["ZTO"] = "BR", ["XSG"] = "AE", ["ILO"] = "IL", ["XSP"] = "SG",
    };

    /// <summary>4th character of the serial number. Confirmed: W = 2023 (Z Flip4, first use 2023-12).</summary>
    private static readonly Dictionary<char, int> SerialYears = new()
    {
        ['M'] = 2019, ['N'] = 2020, ['R'] = 2021, ['T'] = 2022, ['W'] = 2023, ['X'] = 2024, ['Y'] = 2025,
    };

    public static bool IsSamsung(string? brand, string? manufacturer)
        => string.Equals(brand, "samsung", StringComparison.OrdinalIgnoreCase)
        || string.Equals(manufacturer, "samsung", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "SM-F721BZAGEUX" for model "SM-F721B" → color "ZA", sales code "EUX".
    /// The part after the model is: color (2) + package (1) + CSC (3).
    /// </summary>
    public static SamsungInfo Decode(string? productCode, string? model, string? salesCode, string? serialNumber)
    {
        string? colorCode = null;
        string? codeCsc = null;
        if (productCode is { Length: > 0 } && model is { Length: > 0 }
            && productCode.StartsWith(model, StringComparison.OrdinalIgnoreCase)
            && productCode.Length - model.Length == 6)
        {
            colorCode = productCode.Substring(model.Length, 2).ToUpperInvariant();
            codeCsc = productCode[^3..].ToUpperInvariant();
        }

        var csc = salesCode is { Length: 3 } ? salesCode.ToUpperInvariant() : codeCsc;
        return new SamsungInfo
        {
            ProductCode = productCode,
            ColorCode = colorCode,
            ColorName = ColorName(model, colorCode),
            SalesCode = csc,
            SalesRegion = csc is not null && SalesRegions.TryGetValue(csc, out var region) ? region : null,
            ManufacturedEstimate = ManufacturedFromSerial(serialNumber),
        };
    }

    private static string? ColorName(string? model, string? colorCode)
    {
        if (model is not { Length: > 1 } || colorCode is null)
        {
            return null;
        }

        // SM-F721B and SM-F721U share colors: drop the region letter.
        var series = char.IsAsciiLetter(model[^1]) ? model[..^1] : model;
        return Colors.TryGetValue(series, out var codes) && codes.TryGetValue(colorCode, out var name) ? name : null;
    }

    /// <summary>
    /// Samsung serials (11 characters, e.g. "R5CW…") carry the year in the 4th and the month in the
    /// 5th character (1–9, A–C). Unknown letters give null rather than a guess.
    /// </summary>
    public static DateOnly? ManufacturedFromSerial(string? serial)
    {
        if (serial is not { Length: 11 } || !char.IsAsciiLetterUpper(serial[0]))
        {
            return null;
        }

        if (!SerialYears.TryGetValue(char.ToUpperInvariant(serial[3]), out var year))
        {
            return null;
        }

        var month = char.ToUpperInvariant(serial[4]) switch
        {
            >= '1' and <= '9' and var c => c - '0',
            'A' => 10,
            'B' => 11,
            'C' => 12,
            _ => 0,
        };

        return month == 0 ? null : new DateOnly(year, month, 1);
    }
}
