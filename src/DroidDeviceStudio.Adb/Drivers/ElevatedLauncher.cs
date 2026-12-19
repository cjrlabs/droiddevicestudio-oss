using System.ComponentModel;
using System.Diagnostics;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Adb.Drivers;

/// <summary>
/// Starts the app's own exe as administrator with one <c>--elevated-…</c> verb (see <see cref="ElevatedHelper"/>).
/// The main app never runs as administrator; the helper does exactly one job without UI and ends with an exit code.
/// </summary>
/// <remarks>
/// Starts a process without <c>ICommandRunner</c>: elevation needs ShellExecute with "runas", which the runner
/// doesn't do. The run is still recorded in the command log.
/// </remarks>
public sealed class ElevatedLauncher(ICommandLog log, string? executable = null)
{
    private const int ErrorCancelled = 1223;

    /// <param name="argument">One argument without quotes or spaces at its ends (a path or an instance ID).</param>
    /// <param name="logText">What the command log shows instead of the argument (it may identify the phone or user).</param>
    public async Task<DriverInstallResult> RunAsync(string verb, string argument, string logText, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(verb);
        ArgumentException.ThrowIfNullOrEmpty(argument);
        if (argument.Contains('"', StringComparison.Ordinal) || argument.EndsWith('\\'))
        {
            throw new ArgumentException("The argument can't be passed safely.", nameof(argument));
        }

        var exe = executable ?? Environment.ProcessPath ?? throw new InvalidOperationException("The app's own path is unknown.");
        var start = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = $"{verb} \"{argument}\"",
            UseShellExecute = true,
            Verb = "runas",
        };
        var commandLine = $"{Path.GetFileName(exe)} {verb} {logText} (elevated)";
        var started = DateTimeOffset.Now;
        var clock = Stopwatch.StartNew();

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            log.Add(new CommandRecord(CommandKind.Process, commandLine, null, started, clock.Elapsed, null, string.Empty, string.Empty, false, "Administrator prompt declined"));
            return new DriverInstallResult(DriverInstallOutcome.Cancelled, ErrorCancelled);
        }

        if (process is null)
        {
            log.Add(new CommandRecord(CommandKind.Process, commandLine, null, started, clock.Elapsed, null, string.Empty, string.Empty, false, "The helper didn't start"));
            return new DriverInstallResult(DriverInstallOutcome.Failed, -1);
        }

        using (process)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var code = process.ExitCode;
            log.Add(new CommandRecord(CommandKind.Process, commandLine, null, started, clock.Elapsed, code, string.Empty, string.Empty, false, null));
            return code switch
            {
                0 => new DriverInstallResult(DriverInstallOutcome.Installed, 0),
                ElevatedExitCodes.Replug => new DriverInstallResult(DriverInstallOutcome.InstalledReplug, code),
                ElevatedExitCodes.Mismatch => throw new InvalidDataException("The copy checked by the administrator helper didn't match. Nothing was run."),
                ElevatedExitCodes.ClockWrong => throw new DriverClockException("The signature couldn't be checked: the PC's date and time are outside the certificate's validity."),
                _ => new DriverInstallResult(DriverInstallOutcome.Failed, code),
            };
        }
    }
}
