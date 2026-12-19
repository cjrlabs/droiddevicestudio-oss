using System.Globalization;
using System.Runtime.CompilerServices;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Diagnostics;

namespace DroidDeviceStudio.Device;

public interface IDiagnosticsService
{
    /// <summary>Problems the device recorded (DropBox), newest first. Android keeps them for a few days.</summary>
    Task<IReadOnlyList<CrashReport>> GetCrashReportsAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Full text of one report; null when Android has dropped it in the meantime.</summary>
    Task<string?> GetCrashReportAsync(string serial, CrashReport report, CancellationToken cancellationToken);

    /// <summary>
    /// Live log, starting with the last <paramref name="history"/> lines, or with everything from <paramref name="since"/>
    /// on (to continue after a break without a gap). Runs until cancelled or the device disconnects.
    /// </summary>
    IAsyncEnumerable<LogEntry> StreamLogAsync(string serial, int history, CancellationToken cancellationToken, DateTime? since = null);
}

public sealed class DiagnosticsService(IAdbShell shell, TimeProvider time) : IDiagnosticsService
{
    public async Task<IReadOnlyList<CrashReport>> GetCrashReportsAsync(string serial, CancellationToken cancellationToken)
    {
        var result = await shell.RunAsync(serial, "dumpsys dropbox", cancellationToken).ConfigureAwait(false);
        return DropBox.ParseList(result.Output);
    }

    public async Task<string?> GetCrashReportAsync(string serial, CrashReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var stamp = report.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var result = await shell.RunAsync(serial, $"dumpsys dropbox --print '{stamp}'", cancellationToken, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        return DropBox.ExtractEntry(result.Output, report);
    }

    public async IAsyncEnumerable<LogEntry> StreamLogAsync(string serial, int history, [EnumeratorCancellation] CancellationToken cancellationToken, DateTime? since = null)
    {
        // threadtime has no year: take the PC's (wrong for a few seconds around New Year only).
        var year = time.GetLocalNow().Year;
        // -T with a time prints everything from then on ("MM-DD hh:mm:ss.mmm", the threadtime format).
        var start = since is { } from
            ? "'" + from.ToString("MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "'"
            : Math.Max(1, history).ToString(CultureInfo.InvariantCulture);
        var command = $"logcat -v threadtime -T {start}";
        await foreach (var line in shell.StreamAsync(serial, command, cancellationToken).ConfigureAwait(false))
        {
            if (line.Length > 0)
            {
                yield return Logcat.Parse(line, year);
            }
        }
    }
}
