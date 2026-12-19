using DroidDeviceStudio.Adb.Drivers;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Adb.Tests;

public sealed class SamsungUsbDriverInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dds-driver-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Theory]
    [InlineData((ushort)0x04E8, DriverProblem.NotUsableByAdb, true)]
    [InlineData((ushort)0x04E8, DriverProblem.MissingDriver, true)]
    [InlineData((ushort)0x04E8, DriverProblem.Disabled, false)]
    [InlineData((ushort)0x18D1, DriverProblem.NotUsableByAdb, false)]
    public void Handles_samsung_driver_problems(ushort vid, DriverProblem problem, bool expected)
    {
        using var http = new HttpClient();
        var installer = new SamsungUsbDriverInstaller(http, new ElevatedLauncher(new CommandLog()), _dir);

        Assert.Equal(expected, installer.CanInstall(new DriverIssue("X", vid, null, problem, 0, DriverCheck.OemDrivers)));
    }

    [Fact]
    public async Task Rejects_a_download_that_does_not_match_and_runs_nothing()
    {
        using var http = new HttpClient(new StubHandler("not the samsung driver"u8.ToArray()));
        var package = SamsungDriverPackage.Current with { Url = new Uri("https://example.invalid/driver.exe") };
        var log = new CommandLog();
        var installer = new SamsungUsbDriverInstaller(http, new ElevatedLauncher(log), _dir, package);

        await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(new DriverIssue("Samsung", 0x04E8, null, DriverProblem.NotUsableByAdb, 0, DriverCheck.OemDrivers), null, TestContext.Current.CancellationToken));

        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Empty(log.GetEntries());
    }

    private sealed class StubHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }
}
