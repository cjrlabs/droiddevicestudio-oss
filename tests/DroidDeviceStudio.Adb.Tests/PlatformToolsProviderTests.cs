using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using DroidDeviceStudio.Adb.PlatformTools;

namespace DroidDeviceStudio.Adb.Tests;

public sealed class PlatformToolsProviderTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-pt-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private static byte[] BuildZip(bool includeAll = true, string? extraEntry = null)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in PlatformToolsRelease.RequiredFiles.Skip(includeAll ? 0 : 1))
            {
                using var writer = new StreamWriter(zip.CreateEntry("platform-tools/" + name).Open());
                writer.Write(name);
            }

            if (extraEntry is not null)
            {
                zip.CreateEntry(extraEntry);
            }
        }

        return buffer.ToArray();
    }

    private static PlatformToolsRelease ReleaseFor(byte[] zip, string version = "1.0.0")
        => new(version, new Uri("https://example.invalid/pt.zip"), zip.Length, Convert.ToHexStringLower(SHA256.HashData(zip)));

    private PlatformToolsProvider Provider(byte[] served, PlatformToolsRelease release, string? overrideDir = null)
        => new(_data, new HttpClient(new StaticHandler(served)), new ListLogger<PlatformToolsProvider>(), release,
            name => name == PlatformToolsProvider.OverrideVariable ? overrideDir : null);

    [Fact]
    public async Task Installs_verified_files_and_finds_them_afterwards()
    {
        var zip = BuildZip(extraEntry: "platform-tools/sqlite3.exe");
        var provider = Provider(zip, ReleaseFor(zip));
        Assert.Null(provider.Find());

        var progress = new List<double>();
        var location = await provider.InstallAsync(new SyncProgress(progress), TestContext.Current.CancellationToken);

        Assert.Equal("1.0.0", location.Version);
        Assert.Equal("adb.exe", await File.ReadAllTextAsync(location.AdbPath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(location.Directory, "sqlite3.exe")));
        Assert.Equal(1.0, progress[^1]);
        Assert.Equal(location, provider.Find());
    }

    [Fact]
    public async Task Rejects_a_hash_mismatch_and_leaves_nothing_usable()
    {
        var zip = BuildZip();
        var release = ReleaseFor(zip) with { Sha256 = new string('0', 64) };
        var provider = Provider(zip, release);

        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => provider.InstallAsync(null, TestContext.Current.CancellationToken));

        Assert.Null(provider.Find());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_data, "platform-tools")));
    }

    [Fact]
    public async Task Rejects_a_truncated_download()
    {
        var zip = BuildZip();
        var provider = Provider(zip[..^10], ReleaseFor(zip));

        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => provider.InstallAsync(null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rejects_a_zip_without_adb()
    {
        var zip = BuildZip(includeAll: false);
        var provider = Provider(zip, ReleaseFor(zip));

        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => provider.InstallAsync(null, TestContext.Current.CancellationToken));
        Assert.Null(provider.Find());
    }

    [Fact]
    public async Task Removes_older_versions_after_an_update()
    {
        var zip = BuildZip();
        await Provider(zip, ReleaseFor(zip, "1.0.0")).InstallAsync(null, TestContext.Current.CancellationToken);
        await Provider(zip, ReleaseFor(zip, "2.0.0")).InstallAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(["2.0.0"], Directory.EnumerateDirectories(Path.Combine(_data, "platform-tools")).Select(Path.GetFileName));
    }

    [Fact]
    public void Override_folder_wins_and_must_contain_adb()
    {
        var custom = Directory.CreateDirectory(Path.Combine(_data, "custom")).FullName;
        var provider = Provider([], ReleaseFor([]), custom);
        Assert.Throws<DirectoryNotFoundException>(provider.Find);

        File.WriteAllText(Path.Combine(custom, "adb.exe"), "");
        Assert.True(provider.Find()!.IsOverride);
    }

    private sealed class StaticHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
