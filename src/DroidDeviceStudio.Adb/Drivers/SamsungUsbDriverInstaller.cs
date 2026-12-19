using System.Globalization;
using System.Security.Cryptography;
using DroidDeviceStudio.Core.Drivers;

namespace DroidDeviceStudio.Adb.Drivers;

/// <summary>The pinned Samsung USB driver release (developer.samsung.com/android-usb-driver).</summary>
/// <param name="Url">Samsung's download link; it redirects to a short-lived CloudFront URL.</param>
public sealed record SamsungDriverPackage(string Version, Uri Url, long Size, string Sha256)
{
    /// <summary>v1.9.5.0 of 2026-05-06, NSIS installer signed by Samsung Electronics CO., LTD. (KR).</summary>
    public static SamsungDriverPackage Current { get; } = new(
        "1.9.5.0",
        new Uri("https://developer.samsung.com/SDP/file/a2fcaf64-7aa3-49f7-b06f-9e646590d528"),
        37_216_544,
        "0ecc9e47d836a7cff7215ec9cdf33dc7f3e416a7d5ededad522b978b2eb84a20");
}

/// <summary>
/// Installs Samsung's USB driver. Without it Windows binds Samsung's ADB interface to its generic WinUSB
/// driver, which adb can't see (tested on a clean Windows 11 VM with a Galaxy Z Flip4). The download
/// is checked for size, SHA-256 and the Samsung signature; then the elevated helper copies it into an
/// admin-only folder, checks that copy again and runs the NSIS installer silently (/S).
/// </summary>
public sealed class SamsungUsbDriverInstaller(HttpClient http, ElevatedLauncher launcher, string downloadDirectory, SamsungDriverPackage? package = null)
    : IDriverInstaller
{
    private const ushort SamsungVendorId = 0x04E8;
    private const string Publisher = "Samsung Electronics CO., LTD.";

    // CERT_E_EXPIRED: outside the certificate's validity, measured by the PC's clock.
    private const int CertExpired = unchecked((int)0x800B0101);

    private readonly SamsungDriverPackage _package = package ?? SamsungDriverPackage.Current;

    public string DriverName => "Samsung Android USB Driver " + _package.Version;

    public long DownloadSize => _package.Size;

    public bool CanInstall(DriverIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return issue.VendorId == SamsungVendorId && issue.Problem is DriverProblem.MissingDriver or DriverProblem.NotUsableByAdb;
    }

    public async Task<DriverInstallResult> InstallAsync(DriverIssue issue, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var path = await DownloadAndVerifyAsync(progress, cancellationToken).ConfigureAwait(false);
        return await launcher.RunAsync(ElevatedHelper.InstallSamsungDriver, path, Path.GetFileName(path), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The check the elevated helper repeats on its own copy: 0 when size, SHA-256 and Samsung's signature match,
    /// else <see cref="ElevatedExitCodes.Mismatch"/> or <see cref="ElevatedExitCodes.ClockWrong"/>.
    /// </summary>
    internal static int Check(string path, SamsungDriverPackage package)
    {
        using (var stream = File.OpenRead(path))
        {
            if (stream.Length != package.Size || Convert.ToHexStringLower(SHA256.HashData(stream)) != package.Sha256)
            {
                return ElevatedExitCodes.Mismatch;
            }
        }

        var signature = AuthenticodeVerifier.Verify(path);
        return signature.IsSignedBy(Publisher, "KR") ? 0
            : signature.Result == CertExpired ? ElevatedExitCodes.ClockWrong
            : ElevatedExitCodes.Mismatch;
    }

    private async Task<string> DownloadAndVerifyAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(downloadDirectory);
        var path = Path.Combine(downloadDirectory, $"SAMSUNG_USB_Driver_for_Mobile_Phones_v{_package.Version}.exe");

        // A previous download is reused only if it still matches.
        if (File.Exists(path) && new FileInfo(path).Length == _package.Size && await HashOfAsync(path, cancellationToken).ConfigureAwait(false) == _package.Sha256)
        {
            progress?.Report(1);
            return VerifySignature(path);
        }

        var partial = path + ".part";
        using (var response = await http.GetAsync(_package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (source.ConfigureAwait(false))
            await using (target.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > _package.Size)
                    {
                        break;
                    }

                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report((double)total / _package.Size);
                }
            }
        }

        var length = new FileInfo(partial).Length;
        var hash = await HashOfAsync(partial, cancellationToken).ConfigureAwait(false);
        if (length != _package.Size || hash != _package.Sha256)
        {
            File.Delete(partial);
            throw new InvalidDataException(
                $"The Samsung driver download doesn't match version {_package.Version} (size {length}, SHA-256 {hash}). Samsung may have published a new version.");
        }

        File.Move(partial, path, overwrite: true);
        return VerifySignature(path);
    }

    private static string VerifySignature(string path)
    {
        var signature = AuthenticodeVerifier.Verify(path);
        if (signature.IsSignedBy(Publisher, "KR"))
        {
            return path;
        }

        // A wrong clock says nothing about the file: keep it for the next try.
        if (signature.Result == CertExpired)
        {
            throw new DriverClockException("The Samsung signature couldn't be checked: the PC's date and time are outside the certificate's validity.");
        }

        File.Delete(path);
        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
            $"The Samsung driver isn't signed by Samsung (0x{signature.Result:X8}, signer: {signature.Organization ?? "none"})."));
    }

    private static async Task<string> HashOfAsync(string path, CancellationToken cancellationToken)
    {
        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
    }
}
