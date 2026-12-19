using System.Net.Sockets;
using AdvancedSharpAdbClient.Exceptions;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.PlatformTools;

namespace DroidDeviceStudio.Adb.Tests;

public class ErrorClassifierTests
{
    public static TheoryData<Exception, ErrorCause> Cases => new()
    {
        { new AdbException("device unauthorized.\nThis adb server's $ADB_VENDOR_KEYS is not set"), ErrorCause.NotAuthorized },
        { new AdbException("device 'R5XXXXXXXXX' not found"), ErrorCause.DeviceDisconnected },
        { new DeviceNotFoundException("R5XXXXXXXXX"), ErrorCause.DeviceDisconnected },
        { new AdbException("failed", new SocketException((int)SocketError.ConnectionRefused)), ErrorCause.AdbServer },
        { new CommandTimeoutException("adb shell getprop", TimeSpan.FromSeconds(15)), ErrorCause.Timeout },
        { new PlatformToolsVerificationException("hash mismatch"), ErrorCause.ToolsDamaged },
        { new InvalidOperationException("wrapped", new HttpRequestException("no network")), ErrorCause.Network },
        { new InvalidOperationException("something"), ErrorCause.Unknown },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Classifies(Exception error, ErrorCause cause) => Assert.Equal(cause, ErrorClassifier.Classify(error));

    [Fact]
    public void Describes_the_whole_chain_without_stack_trace()
    {
        var text = ErrorClassifier.Describe(new InvalidOperationException("outer", new IOException("inner")));

        Assert.Contains("InvalidOperationException: outer", text, StringComparison.Ordinal);
        Assert.Contains("IOException: inner", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", text, StringComparison.Ordinal);
    }
}
