namespace DroidDeviceStudio.Adb.Commands;

/// <summary>
/// The only way the app starts a process. Every run lands in the command log (for "Show details")
/// and, without its output, in the log file.
/// </summary>
public interface ICommandRunner
{
    /// <exception cref="CommandTimeoutException">The timeout elapsed; the process was stopped.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; the process was stopped.</exception>
    Task<CommandResult> RunAsync(CommandRequest request, CancellationToken cancellationToken = default);
}
