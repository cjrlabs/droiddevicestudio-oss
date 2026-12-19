using DroidDeviceStudio.Adb;
using DroidDeviceStudio.App.Resources;

namespace DroidDeviceStudio.App.ViewModels;

/// <summary>
/// An error as the user sees it everywhere in the app: what happened (the operation's own sentence),
/// what to do (from the cause, when we know it) and the technical text under "Show details".
/// Rendered by the shared template in App.axaml.
/// </summary>
public sealed record UserError(string Message, string? Hint, string? Details)
{
    public bool HasHint => !string.IsNullOrEmpty(Hint);

    public bool HasDetails => !string.IsNullOrEmpty(Details);

    /// <param name="message">What failed, in the words of the operation ("The crash reports couldn't be loaded.").</param>
    /// <param name="error">The exception; its cause adds a "what to do" line.</param>
    /// <param name="commands">Optional: the executed commands with their output (from the command log).</param>
    public static UserError From(string message, Exception error, string? commands = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        var details = ErrorClassifier.Describe(error);
        if (!string.IsNullOrEmpty(commands))
        {
            details += Environment.NewLine + Environment.NewLine + commands;
        }

        return new UserError(message, HintFor(ErrorClassifier.Classify(error)), details);
    }

    /// <summary>A known outcome without an exception.</summary>
    public static UserError Plain(string message, string? hint = null) => new(message, hint, null);

    internal static string? HintFor(ErrorCause cause) => cause switch
    {
        ErrorCause.NotAuthorized => Strings.ErrorHintNotAuthorized,
        ErrorCause.DeviceDisconnected => Strings.ErrorHintDeviceDisconnected,
        ErrorCause.DeviceCommunication => Strings.ErrorHintDeviceCommunication,
        ErrorCause.Timeout => Strings.ErrorHintTimeout,
        ErrorCause.AdbServer => Strings.ErrorHintAdbServer,
        ErrorCause.ToolsDamaged => Strings.ErrorHintToolsDamaged,
        ErrorCause.Network => Strings.ErrorHintNetwork,
        ErrorCause.Certificate => Strings.ErrorHintCertificate,
        ErrorCause.DiskFull => Strings.ErrorHintDiskFull,
        ErrorCause.NoAccess => Strings.ErrorHintNoAccess,
        ErrorCause.FileInUse => Strings.ErrorHintFileInUse,
        _ => null,
    };
}
