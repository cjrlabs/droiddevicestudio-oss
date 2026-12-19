using DroidDeviceStudio.Adb;

namespace DroidDeviceStudio.Device;

public interface IScreenshotService
{
    /// <summary>
    /// The device's screen as PNG. Apps that protect their content (banking, DRM video) come out black; that is
    /// Android's doing, not an error.
    /// </summary>
    /// <exception cref="InvalidDataException">The device didn't produce an image (screen off on some devices, no permission).</exception>
    Task<byte[]> CaptureAsync(string serial, CancellationToken cancellationToken);
}

/// <summary>
/// <c>screencap -p</c> into a file on the device, pulled over the sync protocol. Not via the shell output: the old
/// shell protocol (Android 6 and older) turns "\n" into "\r\n" and breaks binary data.
/// </summary>
public sealed class ScreenshotService(IAdbShell shell) : IScreenshotService
{
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(20);

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public async Task<byte[]> CaptureAsync(string serial, CancellationToken cancellationToken)
    {
        var remote = $"/data/local/tmp/dds-screen-{Guid.NewGuid():N}.png";
        try
        {
            var output = (await shell.RunAsync(serial, $"screencap -p {remote}", cancellationToken, CaptureTimeout).ConfigureAwait(false)).Output;
            using var image = new MemoryStream();
            try
            {
                await shell.PullAsync(serial, remote, image, null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // No file: screencap said why (if anything).
                throw new InvalidDataException("screencap: " + (output.Trim() is { Length: > 0 } text ? text : "no image"), ex);
            }

            var bytes = image.ToArray();
            if (!IsPng(bytes))
            {
                throw new InvalidDataException("screencap: " + (output.Trim() is { Length: > 0 } text ? text : "not a PNG"));
            }

            return bytes;
        }
        finally
        {
            try
            {
                await shell.RunAsync(serial, $"rm -f {remote}", CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Best effort; a leftover in /data/local/tmp does no harm.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    public static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.Length > PngSignature.Length && bytes.StartsWith(PngSignature);
}
