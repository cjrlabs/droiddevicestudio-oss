using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using AdvancedSharpAdbClient.Exceptions;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;

namespace DroidDeviceStudio.Adb;

/// <summary>Causes the user can do something about. Everything else is <see cref="Unknown"/>.</summary>
public enum ErrorCause
{
    Unknown,

    /// <summary>"Allow USB debugging?" not confirmed (or declined) on the device.</summary>
    NotAuthorized,

    /// <summary>The device went away (unplugged, restarting).</summary>
    DeviceDisconnected,

    /// <summary>The device answered with an error or not at all: reconnect, restart.</summary>
    DeviceCommunication,

    /// <summary>The device took too long (busy, screen off on some vendors).</summary>
    Timeout,

    /// <summary>The local adb server couldn't be reached or started (port taken, blocked by security software).</summary>
    AdbServer,

    /// <summary>The downloaded platform-tools didn't match the pinned checksum.</summary>
    ToolsDamaged,

    /// <summary>No internet or the server didn't answer.</summary>
    Network,

    /// <summary>TLS certificate rejected; usually a wrong clock or an intercepting proxy.</summary>
    Certificate,

    DiskFull,

    /// <summary>No permission for a file or folder.</summary>
    NoAccess,

    /// <summary>Another program has the file open.</summary>
    FileInUse,
}

/// <summary>
/// Maps an exception (and its inner exceptions) to a cause the UI can explain in plain words, and to a
/// compact technical text for "Show details" and support.
/// </summary>
public static class ErrorClassifier
{
    private const int HResultDiskFull = unchecked((int)0x80070070);
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);
    private const int HResultSharingViolation = unchecked((int)0x80070020);
    private const int HResultLockViolation = unchecked((int)0x80070021);

    public static ErrorCause Classify(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        // The most specific cause sits deepest: services wrap low-level errors in friendlier ones.
        var cause = ErrorCause.Unknown;
        for (var current = error; current is not null; current = current.InnerException)
        {
            var found = ClassifyOne(current);
            if (found != ErrorCause.Unknown)
            {
                cause = found;
            }
        }

        return cause;
    }

    /// <summary>"Type: message" per exception in the chain, no stack trace.</summary>
    public static string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var lines = new List<string>();
        for (var current = error; current is not null; current = current.InnerException)
        {
            var line = $"{current.GetType().Name}: {current.Message}";
            line += current switch
            {
                HttpRequestException { HttpRequestError: var kind and not HttpRequestError.Unknown } => $" ({kind})",
                SocketException socket => $" ({socket.SocketErrorCode})",
                IOException or UnauthorizedAccessException => string.Create(CultureInfo.InvariantCulture, $" (0x{current.HResult:X8})"),
                _ => string.Empty,
            };
            lines.Add(line);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static ErrorCause ClassifyOne(Exception error) => error switch
    {
        DeviceNotFoundException => ErrorCause.DeviceDisconnected,
        AdbException adb when Mentions(adb, "unauthorized") => ErrorCause.NotAuthorized,
        AdbException adb when Mentions(adb, "not found") || Mentions(adb, "offline") || Mentions(adb, "closed") => ErrorCause.DeviceDisconnected,
        AdbException { InnerException: SocketException } => ErrorCause.AdbServer,
        AdbException or ShellCommandUnresponsiveException or PermissionDeniedException => ErrorCause.DeviceCommunication,
        CommandTimeoutException => ErrorCause.Timeout,
        PlatformToolsVerificationException => ErrorCause.ToolsDamaged,
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => ErrorCause.AdbServer,
        AuthenticationException => ErrorCause.Certificate,
        HttpRequestException or TaskCanceledException { InnerException: TimeoutException } => ErrorCause.Network,
        UnauthorizedAccessException => ErrorCause.NoAccess,
        IOException { HResult: HResultDiskFull or HResultHandleDiskFull } => ErrorCause.DiskFull,
        IOException { HResult: HResultSharingViolation or HResultLockViolation } => ErrorCause.FileInUse,
        _ => ErrorCause.Unknown,
    };

    private static bool Mentions(Exception error, string text) => error.Message.Contains(text, StringComparison.OrdinalIgnoreCase);
}
