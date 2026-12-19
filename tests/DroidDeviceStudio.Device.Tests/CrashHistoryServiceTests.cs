using DroidDeviceStudio.Core.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DroidDeviceStudio.Device.Tests;

public sealed class CrashHistoryServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dds-crash-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDiagnostics _diagnostics = new();
    private readonly FakeTimeProvider _time = new();

    public CrashHistoryServiceTests()
    {
        _time.SetLocalTimeZone(TimeZoneInfo.Utc);
        _time.SetUtcNow(new DateTimeOffset(Now, TimeSpan.Zero));
    }

    private CrashHistoryService Service() => new(_diagnostics, new FixedKeys(), _time, _directory, NullLogger<CrashHistoryService>.Instance);

    private static CrashReport Report(DateTime time, string tag, CrashKind kind, string process)
        => new(time, tag, kind, 100, "Process: " + process, 0) { Process = process };

    [Fact]
    public async Task Keeps_problems_after_android_dropped_them()
    {
        var crash = Report(Now.AddDays(-2), "data_app_crash", CrashKind.AppCrash, "com.example.notes");
        _diagnostics.Reports = [crash, Report(Now.AddDays(-2.5), "SYSTEM_BOOT", CrashKind.SystemLog, "x")];
        _diagnostics.Contents[crash] = "Process: com.example.notes\njava.lang.NullPointerException: Attempt to invoke …\n";

        var first = await Service().UpdateAsync("192.168.1.5:5555", TestContext.Current.CancellationToken);
        Assert.Single(first.Records);
        Assert.Equal("java.lang.NullPointerException", first.Records[0].Cause);

        // Three days later the DropBox is empty: the PC still has the crash, and reads nothing twice.
        _diagnostics.Reports = [];
        _diagnostics.Reads = 0;
        var later = await Service().UpdateAsync("R5CWA1B2C3D", TestContext.Current.CancellationToken);

        Assert.Single(later.Records);
        Assert.Equal(Now.AddDays(-2.5), later.ObservedSince);
        Assert.Equal(0, _diagnostics.Reads);
    }

    [Fact]
    public async Task Reads_each_report_only_once()
    {
        var crash = Report(Now.AddHours(-1), "data_app_anr", CrashKind.AppNotResponding, "com.example.slow");
        _diagnostics.Reports = [crash];
        _diagnostics.Contents[crash] = "Process: com.example.slow\nSubject: Input dispatching timed out\n";

        await Service().UpdateAsync("X", TestContext.Current.CancellationToken);
        await Service().UpdateAsync("X", TestContext.Current.CancellationToken);

        Assert.Equal(1, _diagnostics.Reads);
    }

    [Fact]
    public async Task Clear_forgets_the_history()
    {
        var crash = Report(Now.AddDays(-1), "data_app_crash", CrashKind.AppCrash, "com.example.notes");
        _diagnostics.Reports = [crash];
        _diagnostics.Contents[crash] = "Process: com.example.notes\n";
        var service = Service();
        await service.UpdateAsync("X", TestContext.Current.CancellationToken);

        await service.ClearAsync("X", TestContext.Current.CancellationToken);
        _diagnostics.Reports = [];

        Assert.Empty((await service.UpdateAsync("X", TestContext.Current.CancellationToken)).Records);
    }

    [Fact]
    public async Task A_damaged_file_starts_over()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, FixedKeys.Key + ".json"), "{ not json", TestContext.Current.CancellationToken);
        _diagnostics.Reports = [];

        var history = await Service().UpdateAsync("X", TestContext.Current.CancellationToken);

        Assert.Empty(history.Records);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>The same phone over the cable and over WLAN.</summary>
    private sealed class FixedKeys : IDeviceKeyResolver
    {
        public const string Key = "0123456789abcdef";

        public Task<string> GetAsync(string serial, CancellationToken cancellationToken) => Task.FromResult(Key);

        public void Forget(string serial)
        {
        }
    }

    private sealed class FakeDiagnostics : IDiagnosticsService
    {
        public IReadOnlyList<CrashReport> Reports { get; set; } = [];

        public Dictionary<CrashReport, string> Contents { get; } = [];

        public int Reads { get; set; }

        public Task<IReadOnlyList<CrashReport>> GetCrashReportsAsync(string serial, CancellationToken cancellationToken) => Task.FromResult(Reports);

        public Task<string?> GetCrashReportAsync(string serial, CrashReport report, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Contents.GetValueOrDefault(report));
        }

        public IAsyncEnumerable<LogEntry> StreamLogAsync(string serial, int history, CancellationToken cancellationToken, DateTime? since = null)
            => throw new NotSupportedException();
    }
}
