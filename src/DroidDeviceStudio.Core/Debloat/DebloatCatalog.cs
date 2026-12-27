using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DroidDeviceStudio.Core.Debloat;

/// <summary>How safe removing a package is.</summary>
public enum PackageRisk
{
    /// <summary>Real bloat. Preselected in the ready-made lists.</summary>
    Recommended,

    /// <summary>An app some people use. Listed but not preselected.</summary>
    Optional,

    /// <summary>
    /// Can make the phone hard to use (keyboard, SMS, file picker …). Never in a ready-made list; picking it by hand
    /// shows a warning.
    /// </summary>
    Risky,
}

public enum DebloatListKind
{
    /// <summary>Applies to any Android device.</summary>
    General,

    /// <summary>Apps of one manufacturer.</summary>
    Manufacturer,
}

/// <param name="Id">Package name.</param>
/// <param name="Name">Name people know ("Google Photos"). A product name, the same in every language.</param>
/// <param name="Risk">How safe removing it is.</param>
/// <param name="NoteEn">What removing it means, English (null when the name says it all).</param>
/// <param name="NoteDe">Same in German.</param>
public sealed record CatalogPackage(string Id, string Name, PackageRisk Risk, string? NoteEn, string? NoteDe)
{
    /// <summary>The note in the UI language (German for "de", English otherwise).</summary>
    public string? Note => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? NoteDe ?? NoteEn : NoteEn;
}

/// <param name="Id">"google", "system", "thirdparty", or a manufacturer ("samsung" …). The UI names general lists by id.</param>
/// <param name="Kind">General or manufacturer list.</param>
/// <param name="Name">Brand name of a manufacturer list.</param>
/// <param name="Packages">The list's packages, in catalog order.</param>
public sealed record DebloatList(string Id, DebloatListKind Kind, string? Name, IReadOnlyList<CatalogPackage> Packages);

/// <summary>
/// The package catalog (<c>Debloat/catalog.json</c>, embedded): what each known package is, how safe removing it is,
/// and the ready-made lists. The catalog is data like a database, so its names and the two-language notes live in the
/// JSON, not in the UI resources. Edit the JSON, not the code; the tests check its rules.
/// </summary>
public static class DebloatCatalog
{
    private static readonly Lazy<(Dictionary<string, CatalogPackage> Packages, List<DebloatList> Lists)> Data = new(Load);

    public static IReadOnlyList<DebloatList> Lists => Data.Value.Lists;

    public static IReadOnlyCollection<CatalogPackage> Packages => Data.Value.Packages.Values;

    /// <summary>What the catalog knows about a package, or null.</summary>
    public static CatalogPackage? Find(string package) => Data.Value.Packages.GetValueOrDefault(package);

    public static DebloatList GetList(string id) => Lists.First(l => l.Id == id);

    /// <summary>
    /// The manufacturer list for a device's brand or manufacturer ("samsung", "Xiaomi", "OnePlus"), or null.
    /// Xiaomi's sub-brands use Xiaomi's apps.
    /// </summary>
    public static DebloatList? ForBrand(string? brand, string? manufacturer)
    {
        foreach (var value in new[] { brand, manufacturer })
        {
            var id = value?.Trim().ToLowerInvariant() switch
            {
                "redmi" or "poco" => "xiaomi",
                "honor" => "huawei",
                var other => other,
            };
            if (Lists.FirstOrDefault(l => l.Kind == DebloatListKind.Manufacturer && l.Id == id) is { } list)
            {
                return list;
            }
        }

        return null;
    }

    internal static (Dictionary<string, CatalogPackage> Packages, List<DebloatList> Lists) Parse(Stream json)
    {
        var data = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.CatalogData)
            ?? throw new InvalidDataException("The package catalog is empty.");

        var packages = new Dictionary<string, CatalogPackage>(StringComparer.Ordinal);
        foreach (var p in data.Packages)
        {
            if (!packages.TryAdd(p.Id, new CatalogPackage(p.Id, p.Name, p.Risk, p.Note?.En, p.Note?.De)))
            {
                throw new InvalidDataException($"The catalog lists {p.Id} twice.");
            }
        }

        var lists = data.Lists
            .Select(l => new DebloatList(l.Id, l.Kind, l.Name, [.. l.Packages.Select(id => packages.TryGetValue(id, out var info)
                ? info
                : throw new InvalidDataException($"List {l.Id} names {id}, which isn't in the catalog."))]))
            .ToList();
        return (packages, lists);
    }

    private static (Dictionary<string, CatalogPackage>, List<DebloatList>) Load()
    {
        using var stream = typeof(DebloatCatalog).Assembly.GetManifestResourceStream("DroidDeviceStudio.Core.Debloat.catalog.json")
            ?? throw new InvalidOperationException("The package catalog is not embedded.");
        return Parse(stream);
    }
}

internal sealed class CatalogData
{
    public List<CatalogPackageEntry> Packages { get; set; } = [];

    public List<CatalogListEntry> Lists { get; set; } = [];
}

internal sealed class CatalogPackageEntry
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public PackageRisk Risk { get; set; }

    public CatalogNote? Note { get; set; }
}

internal sealed class CatalogNote
{
    public string? En { get; set; }

    public string? De { get; set; }
}

internal sealed class CatalogListEntry
{
    public string Id { get; set; } = "";

    public DebloatListKind Kind { get; set; }

    public string? Name { get; set; }

    public List<string> Packages { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(CatalogData))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext;
