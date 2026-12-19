namespace DroidDeviceStudio.Core.Devices;

/// <summary>
/// The processor from ro.soc.manufacturer / ro.soc.model (Android 12+). Known part numbers get their product name
/// ("SM8475" → "Snapdragon 8+ Gen 1"); unknown ones are shown as reported.
/// </summary>
public static class Chips
{
    private static readonly Dictionary<string, string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["QTI"] = "Qualcomm",
        ["Qualcomm"] = "Qualcomm",
        ["Google"] = "Google",
        ["Mediatek"] = "MediaTek",
        ["MTK"] = "MediaTek",
        ["Samsung"] = "Samsung",
        ["Unisoc"] = "Unisoc",
        ["Spreadtrum"] = "Unisoc",
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Qualcomm Snapdragon
        ["SM8150"] = "Snapdragon 855",
        ["SM8250"] = "Snapdragon 865",
        ["SM8350"] = "Snapdragon 888",
        ["SM8450"] = "Snapdragon 8 Gen 1",
        ["SM8475"] = "Snapdragon 8+ Gen 1",
        ["SM8550"] = "Snapdragon 8 Gen 2",
        ["SM8650"] = "Snapdragon 8 Gen 3",
        ["SM8750"] = "Snapdragon 8 Elite",
        ["SM7325"] = "Snapdragon 778G",
        ["SM7450"] = "Snapdragon 7 Gen 1",
        ["SM7125"] = "Snapdragon 720G",
        ["SM6375"] = "Snapdragon 695",
        ["SM6225"] = "Snapdragon 680",

        // Google Tensor
        ["GS101"] = "Tensor",
        ["GS201"] = "Tensor G2",
        ["zuma"] = "Tensor G3",
        ["zumapro"] = "Tensor G4",
    };

    /// <summary>"Qualcomm Snapdragon 8+ Gen 1 (SM8475)", "Google Tensor G2 (GS201)"; null when the device doesn't say.</summary>
    public static string? Describe(string? manufacturer, string? model)
    {
        model = model?.Trim();
        if (string.IsNullOrEmpty(model))
        {
            return null;
        }

        var vendor = manufacturer is { Length: > 0 } m ? Vendors.GetValueOrDefault(m.Trim(), m.Trim()) : null;
        var name = Names.TryGetValue(model, out var known) ? $"{known} ({model})" : model;
        return vendor is null || name.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? name : $"{vendor} {name}";
    }
}
