using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Adb.Scrcpy;

namespace DroidDeviceStudio.Adb.Tests;

public sealed class ScrcpyProviderTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dds-scrcpy-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private static byte[] BuildZip(string folder, bool includeAll = true)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in ScrcpyRelease.RequiredFiles.Skip(includeAll ? 0 : 1).Append("adb.exe"))
            {
                using var writer = new StreamWriter(zip.CreateEntry(folder + name).Open());
                writer.Write(name);
            }
        }

        return buffer.ToArray();
    }

    private ScrcpyProvider Provider(byte[] zip, string version = "9.9")
        => new(_data, new HttpClient(new StaticHandler(zip)), new ListLogger<ScrcpyProvider>(),
            new ScrcpyRelease(version, new Uri("https://example.invalid/s.zip"), zip.Length, Convert.ToHexStringLower(SHA256.HashData(zip))),
            _ => null);

    [Fact]
    public async Task Installs_only_what_scrcpy_needs_without_its_adb()
    {
        var provider = Provider(BuildZip("scrcpy-win64-v9.9/"));
        Assert.Null(provider.Find());

        var location = await provider.InstallAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal("scrcpy.exe", await File.ReadAllTextAsync(location.ExePath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(location.Directory, "adb.exe")));
        Assert.Equal(location, provider.Find());
    }

    [Fact]
    public async Task Rejects_a_zip_from_another_version_folder()
    {
        var provider = Provider(BuildZip("scrcpy-win64-v1.0/"));

        await Assert.ThrowsAsync<PlatformToolsVerificationException>(() => provider.InstallAsync(null, TestContext.Current.CancellationToken));
        Assert.Null(provider.Find());
    }

    [Fact]
    public void Pinned_release_is_the_github_build()
    {
        Assert.Equal("https", ScrcpyRelease.Pinned.Url.Scheme);
        Assert.Contains("/Genymobile/scrcpy/releases/download/v" + ScrcpyRelease.Pinned.Version + "/", ScrcpyRelease.Pinned.Url.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(64, ScrcpyRelease.Pinned.Sha256.Length);
    }

    private sealed class StaticHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }
}
