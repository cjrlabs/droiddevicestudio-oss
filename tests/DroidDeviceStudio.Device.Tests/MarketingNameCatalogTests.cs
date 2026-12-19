using Microsoft.Extensions.Logging.Abstractions;

namespace DroidDeviceStudio.Device.Tests;

public sealed class MarketingNameCatalogTests : IDisposable
{
    private const string Csv = "Retail Branding,Marketing Name,Device,Model\r\n"
        + "\"Samsung\",\"Galaxy Z Flip4\",\"b4q\",\"SM-F721B\"\r\n"
        + "Google,Pixel 7,panther,Pixel 7\r\n"
        + "Acme,\"Phone, \"\"Pro\"\"\",acme1,X1\r\n"
        + "Acme,Phone Lite,acme2,X1\r\n"
        + "broken line\r\n";

    private readonly HttpClient _http = new();
    private readonly MarketingNameCatalog _catalog;

    public MarketingNameCatalogTests()
    {
        _catalog = new MarketingNameCatalog(Path.GetTempPath(), _http, NullLogger<MarketingNameCatalog>.Instance);
        _catalog.Load(Csv);
    }

    public void Dispose()
    {
        _catalog.Dispose();
        _http.Dispose();
    }

    [Fact]
    public void Parses_quoted_fields()
    {
        var index = MarketingNameCatalog.Parse(Csv);

        Assert.Equal(3, index.Count);
        Assert.Equal("Phone, \"Pro\"", index["X1"][0].Name);
    }

    [Fact]
    public void Finds_by_model_case_insensitive() => Assert.Equal("Galaxy Z Flip4", _catalog.Find("sm-f721b", null));

    [Fact]
    public void Ambiguous_models_need_the_code_name()
    {
        Assert.Null(_catalog.Find("X1", null));
        Assert.Equal("Phone Lite", _catalog.Find("X1", "acme2"));
    }

    [Fact]
    public void Unknown_or_empty_models_give_null()
    {
        Assert.Null(_catalog.Find("SM-X999", "x"));
        Assert.Null(_catalog.Find(null, null));
    }
}
