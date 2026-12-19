using System.Globalization;
using System.IO.Compression;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.Device;

public enum AppTransferStage
{
    /// <summary>APK files go to the device (or come from it, for export).</summary>
    Copying,

    /// <summary>pm installs; the device may show a prompt (Play Protect).</summary>
    Installing,

    /// <summary>XAPK game data goes to /sdcard/Android/obb.</summary>
    CopyingData,
}

/// <summary><paramref name="Fraction"/> 0..1 while copying, null while the device works (installing).</summary>
public sealed record AppTransferProgress(AppTransferStage Stage, double? Fraction);

public interface IAppTransfer
{
    /// <summary>
    /// Installs one app from <paramref name="files"/>: one APK, several split APKs of the same app, or one .apks/.xapk.
    /// Replaces an installed version (<c>-r</c>), never downgrades. Files are pushed over the sync protocol and
    /// installed with pm; leftovers in /data/local/tmp are removed in any case.
    /// </summary>
    /// <exception cref="InvalidDataException">No APK in the given files.</exception>
    /// <exception cref="AppOperationException">pm refused; <see cref="AppOperationException.FailureCode"/> tells why.</exception>
    Task InstallAsync(string serial, IReadOnlyList<string> files, IProgress<AppTransferProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the app's APK to <paramref name="targetPath"/>. An app with splits is saved as an .apks zip (base +
    /// splits), which this app and SAI can install again. Writes to a temporary file first, so a cancelled export
    /// never leaves half a file under the chosen name.
    /// </summary>
    Task ExportAsync(string serial, AppPackage app, string targetPath, IProgress<AppTransferProgress>? progress, CancellationToken cancellationToken);
}

public sealed class AppTransfer(IAdbShell shell) : IAppTransfer
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(5);

    private sealed record LocalFile(string Path, long Length);

    public async Task InstallAsync(string serial, IReadOnlyList<string> files, IProgress<AppTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var work = Directory.CreateTempSubdirectory("dds-install-");
        var remotePrefix = $"/data/local/tmp/dds-{Guid.NewGuid():N}";
        var pushed = false;
        try
        {
            var (apks, obbs) = Collect(files, work.FullName);
            if (apks.Count == 0)
            {
                throw new InvalidDataException("No APK in the selected files.");
            }

            // 1. Copy. Progress covers APKs and game data together, it's all waiting for the cable.
            var total = Math.Max(1, apks.Sum(a => a.Length) + obbs.Sum(o => o.File.Length));
            var done = 0L;
            var remote = new List<string>();
            for (var i = 0; i < apks.Count; i++)
            {
                var path = $"{remotePrefix}-{i.ToString(CultureInfo.InvariantCulture)}.apk";
                pushed = true;
                await PushAsync(serial, apks[i], path, AppTransferStage.Copying, done, total, progress, cancellationToken).ConfigureAwait(false);
                done += apks[i].Length;
                remote.Add(path);
            }

            // 2. Install. From here on pm decides; cancelling would leave the device in an unknown state.
            progress?.Report(new AppTransferProgress(AppTransferStage.Installing, null));
            if (remote.Count == 1)
            {
                await RunPmAsync(serial, $"pm install -r {remote[0]}", InstallTimeout).ConfigureAwait(false);
            }
            else
            {
                await InstallSessionAsync(serial, remote).ConfigureAwait(false);
            }

            // 3. XAPK game data, after the app exists (its obb folder belongs to it).
            foreach (var obb in obbs)
            {
                await PushAsync(serial, obb.File, "/sdcard/" + obb.DevicePath, AppTransferStage.CopyingData, done, total, progress, cancellationToken).ConfigureAwait(false);
                done += obb.File.Length;
            }
        }
        finally
        {
            if (pushed)
            {
                try
                {
                    await shell.RunAsync(serial, $"rm -f {remotePrefix}-*", CancellationToken.None).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Best effort: /data/local/tmp is cleared by Android anyway at some point.
                catch (Exception)
#pragma warning restore CA1031
                {
                }
            }

            TryDelete(work);
        }
    }

    public async Task ExportAsync(string serial, AppPackage app, string targetPath, IProgress<AppTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrEmpty(targetPath);
        AppService.RequireValidName(app.PackageName);

        var paths = AppParsers.ParsePmPath((await shell.RunAsync(serial, $"pm path {app.PackageName}", cancellationToken).ConfigureAwait(false)).Output);
        if (paths.Count == 0)
        {
            throw new AppOperationException(null, $"pm path {app.PackageName}: no APK found");
        }

        // Sizes for the progress bar; without them the bar just counts files.
        var sizes = await GetSizesAsync(serial, paths, cancellationToken).ConfigureAwait(false);
        var total = Math.Max(1, sizes.Sum());
        var part = targetPath + ".part";
        try
        {
            var done = 0L;
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (paths.Count == 1)
                {
                    await PullAsync(serial, paths[0], output, done, total, progress, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // APKs are compressed already; storing them keeps the export fast.
                    using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                    for (var i = 0; i < paths.Count; i++)
                    {
                        var entry = zip.CreateEntry(Path.GetFileName(paths[i]), CompressionLevel.NoCompression);
                        await using var entryStream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                        await PullAsync(serial, paths[i], entryStream, done, total, progress, cancellationToken).ConfigureAwait(false);
                        done += sizes[i];
                    }
                }
            }

            File.Move(part, targetPath, overwrite: true);
        }
        catch
        {
            File.Delete(part);
            throw;
        }
    }

    /// <summary>Expands bundles into <paramref name="work"/>. Zip entries get neutral names, never their own paths.</summary>
    private static (List<LocalFile> Apks, List<(LocalFile File, string DevicePath)> Obbs) Collect(IReadOnlyList<string> files, string work)
    {
        var apks = new List<LocalFile>();
        var obbs = new List<(LocalFile, string)>();
        var n = 0;
        foreach (var file in files)
        {
            switch (ApkFiles.Classify(file))
            {
                case ApkFileKind.Apk:
                    apks.Add(new LocalFile(file, new FileInfo(file).Length));
                    break;
                case ApkFileKind.Bundle:
                    using (var stream = File.OpenRead(file))
                    {
                        var content = ApkFiles.Inspect(stream);
                        stream.Position = 0;
                        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                        foreach (var name in content.ApkEntries)
                        {
                            apks.Add(Extract(archive, name, Path.Combine(work, $"{n++}.apk")));
                        }

                        foreach (var obb in content.ObbEntries)
                        {
                            obbs.Add((Extract(archive, obb.EntryName, Path.Combine(work, $"{n++}.obb")), obb.DevicePath));
                        }
                    }

                    break;
                default:
                    throw new InvalidDataException($"Not an app file: {Path.GetFileName(file)}");
            }
        }

        return (apks, obbs);

        static LocalFile Extract(ZipArchive archive, string entryName, string target)
        {
            var entry = archive.GetEntry(entryName) ?? throw new InvalidDataException($"Missing zip entry {entryName}");
            entry.ExtractToFile(target);
            return new LocalFile(target, entry.Length);
        }
    }

    /// <summary>Several APKs of one app: one install session, all parts written, then committed together.</summary>
    private async Task InstallSessionAsync(string serial, List<string> remote)
    {
        var create = await shell.RunAsync(serial, "pm install-create -r", CancellationToken.None).ConfigureAwait(false);
        if (ApkFiles.ParseSessionId(create.Output) is not { } session)
        {
            var failed = AppParsers.ParsePmResult(create.Output);
            throw new AppOperationException(failed.FailureCode, failed.Message ?? create.Output.Trim());
        }

        var id = session.ToString(CultureInfo.InvariantCulture);
        try
        {
            for (var i = 0; i < remote.Count; i++)
            {
                await RunPmAsync(serial, $"pm install-write {id} {i.ToString(CultureInfo.InvariantCulture)}.apk {remote[i]}", AdbShell.DefaultTimeout).ConfigureAwait(false);
            }

            await RunPmAsync(serial, $"pm install-commit {id}", InstallTimeout).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await shell.RunAsync(serial, $"pm install-abandon {id}", CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The original error is the one that matters.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            throw;
        }
    }

    private async Task RunPmAsync(string serial, string command, TimeSpan timeout)
    {
        // No cancellation once pm runs: stopping halfway helps nobody.
        var output = (await shell.RunAsync(serial, command, CancellationToken.None, timeout).ConfigureAwait(false)).Output;
        var result = AppParsers.ParsePmResult(output);
        if (!result.Succeeded)
        {
            throw new AppOperationException(result.FailureCode, result.Message ?? result.FailureCode ?? output.Trim());
        }
    }

    private async Task PushAsync(string serial, LocalFile file, string remotePath, AppTransferStage stage, long done, long total,
        IProgress<AppTransferProgress>? progress, CancellationToken cancellationToken)
    {
        await using var source = File.OpenRead(file.Path);
        var bytes = progress is null ? null : new Progress<long>(sent => progress.Report(new AppTransferProgress(stage, Math.Min(1, (done + sent) / (double)total))));
        await shell.PushAsync(serial, source, remotePath, bytes, cancellationToken).ConfigureAwait(false);
    }

    private async Task PullAsync(string serial, string remotePath, Stream target, long done, long total,
        IProgress<AppTransferProgress>? progress, CancellationToken cancellationToken)
    {
        var bytes = progress is null ? null : new Progress<long>(received => progress.Report(new AppTransferProgress(AppTransferStage.Copying, Math.Min(1, (done + received) / (double)total))));
        await shell.PullAsync(serial, remotePath, target, bytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>stat -c %s</c> for all paths in one call; 0 for anything unreadable.</summary>
    private async Task<long[]> GetSizesAsync(string serial, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var sizes = new long[paths.Count];
        try
        {
            var output = (await shell.RunAsync(serial, "stat -c %s " + string.Join(' ', paths), cancellationToken).ConfigureAwait(false)).Output;
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < sizes.Length && i < lines.Length; i++)
            {
                sizes[i] = long.TryParse(lines[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Recorded in the command log.
        }

        return sizes;
    }

    private static void TryDelete(DirectoryInfo directory)
    {
        try
        {
            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
