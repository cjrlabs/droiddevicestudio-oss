using System.IO.Compression;
using System.Security.Cryptography;

namespace DroidDeviceStudio.Adb.PlatformTools;

/// <summary>One zip at a fixed URL, with the size and SHA-256 it must have.</summary>
/// <param name="EntryPrefix">Folder inside the zip that holds the files, e.g. <c>platform-tools/</c>.</param>
/// <param name="Files">The files we use from that folder; everything else in the zip stays out.</param>
internal sealed record PinnedZip(string Version, Uri Url, long Size, string Sha256, string EntryPrefix, IReadOnlyList<string> Files);

/// <summary>
/// Downloads a pinned zip into <c>&lt;root&gt;\&lt;version&gt;</c>: checks size and SHA-256 while downloading, extracts only
/// the known files by name (no entry can write outside the folder), and marks the folder as verified at the end.
/// A folder without the marker never counts. Shared by platform-tools and scrcpy.
/// </summary>
internal sealed class PinnedToolInstaller(string root, HttpClient http, PinnedZip zip)
{
    private const string Marker = ".verified";

    public string VersionDirectory => Path.Combine(root, zip.Version);

    public bool IsInstalled => File.Exists(Path.Combine(VersionDirectory, Marker));

    /// <exception cref="PlatformToolsVerificationException">Wrong size, wrong hash or a file missing in the zip.</exception>
    public async Task InstallAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (IsInstalled)
        {
            return;
        }

        Directory.CreateDirectory(root);
        var zipPath = Path.Combine(root, $"{zip.Version}.zip.download");
        var staging = Path.Combine(root, $"{zip.Version}.staging");
        try
        {
            await DownloadAsync(zipPath, progress, cancellationToken).ConfigureAwait(false);
            Unpack(zipPath, staging);

            if (Directory.Exists(VersionDirectory))
            {
                Directory.Delete(VersionDirectory, recursive: true);
            }

            Directory.Move(staging, VersionDirectory);
            await File.WriteAllTextAsync(Path.Combine(VersionDirectory, Marker), zip.Sha256, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(zipPath);
            TryDeleteDirectory(staging);
        }

        RemoveOtherVersions();
    }

    private async Task DownloadAsync(string zipPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(zip.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var target = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > zip.Size)
                {
                    throw new PlatformToolsVerificationException($"The download is larger than the expected {zip.Size} bytes.");
                }

                sha.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                progress?.Report((double)total / zip.Size);
            }

            if (total != zip.Size)
            {
                throw new PlatformToolsVerificationException($"The download has {total} bytes instead of {zip.Size}.");
            }
        }

        var actual = Convert.ToHexStringLower(sha.GetHashAndReset());
        if (!string.Equals(actual, zip.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new PlatformToolsVerificationException($"SHA-256 mismatch: expected {zip.Sha256}, got {actual}.");
        }
    }

    private void Unpack(string zipPath, string staging)
    {
        TryDeleteDirectory(staging);
        Directory.CreateDirectory(staging);

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var name in zip.Files)
        {
            var entry = archive.GetEntry(zip.EntryPrefix + name)
                ?? throw new PlatformToolsVerificationException($"The download has no {name}.");
            entry.ExtractToFile(Path.Combine(staging, name));
        }
    }

    private void RemoveOtherVersions()
    {
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!string.Equals(Path.GetFileName(directory), zip.Version, StringComparison.OrdinalIgnoreCase))
            {
                // A program may still run from there (old adb server, open mirror window); then it goes next time.
                TryDeleteDirectory(directory);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
