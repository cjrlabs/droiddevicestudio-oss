using System.Text;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Debloat;

namespace DroidDeviceStudio.Core.Tests;

public class DebloatCatalogTests
{
    [Fact]
    public void Every_package_name_is_valid_and_named()
    {
        Assert.NotEmpty(DebloatCatalog.Packages);
        Assert.All(DebloatCatalog.Packages, p =>
        {
            // Package names go into pm command lines: only what Android allows.
            Assert.True(p.Id.Length > 0 && p.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'), p.Id);
            Assert.False(string.IsNullOrWhiteSpace(p.Name), p.Id);
        });
    }

    [Fact]
    public void Lists_never_contain_risky_packages()
        => Assert.All(DebloatCatalog.Lists, l => Assert.DoesNotContain(l.Packages, p => p.Risk == PackageRisk.Risky));

    [Fact]
    public void Lists_have_no_duplicates_and_manufacturer_lists_a_name()
    {
        Assert.All(DebloatCatalog.Lists, l =>
        {
            Assert.NotEmpty(l.Packages);
            Assert.Equal(l.Packages.Count, l.Packages.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(l.Kind == DebloatListKind.Manufacturer, !string.IsNullOrEmpty(l.Name));
        });

        // The page names these three itself.
        Assert.Equal(["google", "system", "thirdparty"], DebloatCatalog.Lists.Where(l => l.Kind == DebloatListKind.General).Select(l => l.Id));
    }

    [Fact]
    public void Risky_and_optional_packages_explain_themselves_in_both_languages()
        => Assert.All(DebloatCatalog.Packages.Where(p => p.Risk != PackageRisk.Recommended), p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.NoteEn), p.Id);
            Assert.False(string.IsNullOrWhiteSpace(p.NoteDe), p.Id);
        });

    [Theory]
    [InlineData("com.google.android.inputmethod.latin")]
    [InlineData("com.google.android.apps.messaging")]
    [InlineData("com.samsung.android.messaging")]
    [InlineData("com.google.android.documentsui")]
    [InlineData("com.android.chrome")]
    public void Known_dangerous_packages_are_risky(string package)
        => Assert.Equal(PackageRisk.Risky, DebloatCatalog.Find(package)?.Risk);

    [Theory]
    [InlineData("samsung", "samsung", "samsung")]
    [InlineData("google", "Google", null)]
    [InlineData("Redmi", "Xiaomi", "xiaomi")]
    [InlineData("POCO", "Xiaomi", "xiaomi")]
    [InlineData("OnePlus", "OnePlus", "oneplus")]
    [InlineData("AYN", "AYN", null)]
    [InlineData(null, null, null)]
    public void The_manufacturer_list_follows_the_brand(string? brand, string? manufacturer, string? expected)
        => Assert.Equal(expected, DebloatCatalog.ForBrand(brand, manufacturer)?.Id);

    [Fact]
    public void A_list_naming_an_unknown_package_is_rejected()
    {
        const string Json = """{"packages":[{"id":"com.a","name":"A","risk":"recommended"}],"lists":[{"id":"x","kind":"general","packages":["com.b"]}]}""";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Json));

        Assert.Throws<InvalidDataException>(() => DebloatCatalog.Parse(stream));
    }

    [Fact]
    public void A_package_listed_twice_is_rejected()
    {
        const string Json = """{"packages":[{"id":"com.a","name":"A","risk":"recommended"},{"id":"com.a","name":"A2","risk":"risky"}],"lists":[]}""";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Json));

        Assert.Throws<InvalidDataException>(() => DebloatCatalog.Parse(stream));
    }
}

public class DebloatBatchTests
{
    [Fact]
    public async Task Every_package_is_tried_and_counted()
    {
        var calls = new List<string>();
        var reported = new List<PackageResult>();

        var summary = await DebloatBatch.RunAsync(["com.a", "com.gone", "com.throws", "com.bad", "com.sys", "com.b"], (p, _) =>
        {
            calls.Add(p);
            return p switch
            {
                "com.gone" => Task.FromResult(new PackageResult(p, PackageOutcome.Skipped)),
                "com.throws" => throw new IOException("device offline"),
                "com.sys" => Task.FromResult(new PackageResult(p, PackageOutcome.Disabled)),
                "com.bad" => Task.FromResult(new PackageResult(p, PackageOutcome.Failed)),
                _ => Task.FromResult(new PackageResult(p, PackageOutcome.Done)),
            };
        }, new SyncProgress(reported.Add), TestContext.Current.CancellationToken);

        Assert.Equal(new BatchSummary(Done: 2, Disabled: 1, Skipped: 1, Failed: 2, Cancelled: false), summary);
        Assert.Equal(["com.a", "com.gone", "com.throws", "com.bad", "com.sys", "com.b"], calls);
        Assert.Equal(6, reported.Count);
        Assert.IsType<IOException>(reported.Single(r => r.Package == "com.throws").Error);
    }

    [Fact]
    public async Task Cancelling_stops_before_the_next_package()
    {
        using var cts = new CancellationTokenSource();
        var calls = new List<string>();

        var summary = await DebloatBatch.RunAsync(["com.a", "com.b"], (p, _) =>
        {
            calls.Add(p);
            cts.Cancel();
            return Task.FromResult(new PackageResult(p, PackageOutcome.Done));
        }, null, cts.Token);

        Assert.Equal(["com.a"], calls);
        Assert.Equal(new BatchSummary(Done: 1, Disabled: 0, Skipped: 0, Failed: 0, Cancelled: true), summary);
    }

    [Theory]
    [InlineData("Failure [only root can delete system app for a particular user]\n", true)]
    [InlineData("Failure [DELETE_FAILED_USER_RESTRICTED]\n", false)]
    [InlineData("Failure [DELETE_FAILED_INTERNAL_ERROR]\n", false)]
    public void Android_17_system_app_block_is_detected(string output, bool expected)
        => Assert.Equal(expected, DebloatBatch.IsRemovalBlocked(Failure(output)));

    [Theory]
    [InlineData("Failure [not installed for 0]\n", true)]
    [InlineData("java.lang.IllegalArgumentException: Unknown package: com.x\n", true)]
    [InlineData("Failure [DELETE_FAILED_INTERNAL_ERROR]\n", false)]
    [InlineData("Failure [DELETE_FAILED_USER_RESTRICTED]\n", false)]
    public void Packages_that_are_already_gone_are_recognised(string output, bool expected)
        => Assert.Equal(expected, DebloatBatch.IsAlreadyGone(Failure(output)));

    /// <summary>The exception AppService throws for this pm output.</summary>
    private static AppOperationException Failure(string output)
    {
        var result = AppParsers.ParsePmResult(output);
        Assert.False(result.Succeeded);
        return new AppOperationException(result.FailureCode, result.Message ?? result.FailureCode ?? output.Trim());
    }

    private sealed class SyncProgress(Action<PackageResult> report) : IProgress<PackageResult>
    {
        public void Report(PackageResult value) => report(value);
    }
}
