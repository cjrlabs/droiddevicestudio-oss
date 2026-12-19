using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Core.Commands;

namespace DroidDeviceStudio.Adb.Tests;

/// <summary>Runs against a real adb.exe from PATH; skipped where none is installed (CI).</summary>
public class RunnerAdbCommandLineClientTests
{
    [Fact]
    public async Task Library_calls_to_adb_exe_go_through_the_runner()
    {
        var adb = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "adb.exe"))
            .FirstOrDefault(File.Exists);
        if (adb is null)
        {
            Assert.Skip("adb.exe not on PATH");
        }

        var log = new CommandLog();
        var client = new RunnerAdbCommandLineClient(adb, new ProcessCommandRunner(log, new ListLogger<ProcessCommandRunner>()));

        // "adb version" never touches the running server.
        var version = await client.GetVersionAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(version.AdbVersion);
        Assert.True(version.AdbVersion.Major >= 1);
        var record = Assert.Single(log.GetEntries());
        Assert.Equal("adb.exe version", record.CommandLine);
        Assert.Contains("Android Debug Bridge", record.Output, StringComparison.Ordinal);
    }
}
