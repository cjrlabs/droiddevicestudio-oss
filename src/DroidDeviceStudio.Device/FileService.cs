using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Files;

namespace DroidDeviceStudio.Device;

/// <summary>Bytes copied of the total, and the file being copied right now.</summary>
public sealed record FileTransferProgress(long Done, long Total, string CurrentName)
{
    public double? Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : null;
}

/// <summary>What a download or upload did. <paramref name="Target"/>: the first item, under the name it got.</summary>
public sealed record FileTransferResult(int Files, long Bytes, string Target);

/// <summary>
/// Files in the device's shared storage (internal storage, SD cards). All commands go through <see cref="IAdbShell"/>,
/// copies over the sync protocol. Operations are limited to the storage volumes; nothing here can touch the system.
/// </summary>
public interface IFileService
{
    /// <summary>Internal storage first, then SD cards / USB sticks.</summary>
    Task<IReadOnlyList<StorageVolume>> GetVolumesAsync(string serial, CancellationToken cancellationToken);

    /// <exception cref="RemoteFileException">The folder is missing or can't be read.</exception>
    Task<IReadOnlyList<RemoteEntry>> ListAsync(string serial, string folder, CancellationToken cancellationToken);

    /// <summary>Creates <paramref name="name"/> in <paramref name="folder"/>; returns its path.</summary>
    /// <exception cref="RemoteFileException">Name taken (<see cref="RemoteFileProblem.AlreadyExists"/>) or not allowed.</exception>
    Task<string> CreateFolderAsync(string serial, string folder, string name, CancellationToken cancellationToken);

    /// <summary>Renames in place; never overwrites.</summary>
    Task<string> RenameAsync(string serial, string path, string newName, CancellationToken cancellationToken);

    /// <summary>Deletes files and folders (with everything inside). Volume roots are refused.</summary>
    Task DeleteAsync(string serial, IReadOnlyList<string> paths, CancellationToken cancellationToken);

    /// <summary>
    /// Copies <paramref name="entries"/> (files and whole folders) into <paramref name="localFolder"/>. Existing names
    /// get " (2)" like in Explorer; nothing is overwritten. Files are written as .part first, so a cancelled copy
    /// leaves no half file under the real name.
    /// </summary>
    Task<FileTransferResult> DownloadAsync(string serial, IReadOnlyList<RemoteEntry> entries, string localFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Copies local files and folders into <paramref name="remoteFolder"/>, keeping their modification times. Names
    /// already there get " (2)"; a file broken off by cancel or error is removed again.
    /// </summary>
    Task<FileTransferResult> UploadAsync(string serial, IReadOnlyList<string> localPaths, string remoteFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken);
}

public sealed class FileService(IAdbShell shell) : IFileService
{
    private static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyList<StorageVolume>> GetVolumesAsync(string serial, CancellationToken cancellationToken)
    {
        var volumes = new List<StorageVolume> { await VolumeAsync(serial, RemoteFiles.InternalRoot, true, "", cancellationToken).ConfigureAwait(false) };
        var external = RemoteFiles.ParseExternalVolumes((await shell.RunAsync(serial, "ls /storage", cancellationToken).ConfigureAwait(false)).Output);
        foreach (var id in external)
        {
            volumes.Add(await VolumeAsync(serial, "/storage/" + id, false, id, cancellationToken).ConfigureAwait(false));
        }

        return volumes;
    }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string serial, string folder, CancellationToken cancellationToken)
    {
        // Reading works anywhere (the system area in expert mode); writing only in the shared storage.
        RequireClean(folder);
        var output = await shell.RunAsync(serial, RemoteFiles.ListCommand(folder), cancellationToken, ListTimeout).ConfigureAwait(false);
        return RemoteFiles.ParseListing(output.Output, folder);
    }

    public async Task<string> CreateFolderAsync(string serial, string folder, string name, CancellationToken cancellationToken)
    {
        var path = Child(folder, name);
        await RunCheckedAsync(serial, $"mkdir -- {RemoteFiles.Quote(path)}", cancellationToken).ConfigureAwait(false);
        return path;
    }

    public async Task<string> RenameAsync(string serial, string path, string newName, CancellationToken cancellationToken)
    {
        RequireStorage(path, allowRoot: false);
        var target = Child(RemoteFiles.Parent(path), newName);
        if (target == path)
        {
            return path;
        }

        // mv would move into an existing folder of that name or replace a file: check first. Same name in another
        // case is a real rename on the case-insensitive storage, so that check uses the exact name only.
        var exists = await shell.RunAsync(serial, $"[ -e {RemoteFiles.Quote(target)} ] && echo yes", cancellationToken).ConfigureAwait(false);
        if (exists.Output.Trim() == "yes" && !string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
        {
            throw new RemoteFileException(RemoteFileProblem.AlreadyExists, $"{target} already exists.");
        }

        await RunCheckedAsync(serial, $"mv -- {RemoteFiles.Quote(path)} {RemoteFiles.Quote(target)}", cancellationToken).ConfigureAwait(false);
        return target;
    }

    public async Task DeleteAsync(string serial, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return;
        }

        foreach (var path in paths)
        {
            RequireStorage(path, allowRoot: false);
        }

        await RunCheckedAsync(serial, $"rm -rf -- {string.Join(' ', paths.Select(RemoteFiles.Quote))}", cancellationToken, DeleteTimeout).ConfigureAwait(false);
    }

    public async Task<FileTransferResult> DownloadAsync(string serial, IReadOnlyList<RemoteEntry> entries, string localFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrEmpty(localFolder);

        // Plan first (folder contents, total size), so the progress bar means something.
        var plan = new List<(RemoteEntry Entry, string Local)>();
        string? firstTarget = null;
        foreach (var entry in entries.Where(e => e.Kind != RemoteEntryKind.Other))
        {
            RequireClean(entry.Path);
            if (entry.IsDirectory && RemoteFiles.IsPseudoFileSystem(entry.Path))
            {
                throw new ArgumentException($"{entry.Path} is a kernel folder and can't be copied as a whole.", nameof(entries));
            }

            var name = RemoteFiles.UniqueName(RemoteFiles.ToWindowsName(entry.Name), entry.IsDirectory,
                n => File.Exists(Path.Combine(localFolder, n)) || Directory.Exists(Path.Combine(localFolder, n)) || plan.Any(p => p.Local == Path.Combine(localFolder, n)));
            var local = Path.Combine(localFolder, name);
            firstTarget ??= local;
            plan.Add((entry, local));
            if (entry.IsDirectory)
            {
                var output = await shell.RunAsync(serial, RemoteFiles.ListTreeCommand(entry.Path), cancellationToken, ListTimeout).ConfigureAwait(false);
                foreach (var child in RemoteFiles.ParseListing(output.Output, entry.Path).Where(c => c.Kind != RemoteEntryKind.Other))
                {
                    var relative = child.Path[(entry.Path.Length + 1)..].Split('/').Select(RemoteFiles.ToWindowsName);
                    plan.Add((child, Path.Combine([local, .. relative])));
                }
            }
        }

        var total = plan.Sum(p => p.Entry.Size);
        long done = 0;
        var files = 0;
        foreach (var (entry, local) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(local);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            var part = local + ".part";
            var before = done;
            progress?.Report(new FileTransferProgress(done, total, entry.Name));
            try
            {
                await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    var name = entry.Name;
                    await shell.PullAsync(serial, entry.Path, target,
                        progress is null ? null : new SyncProgress(b => progress.Report(new FileTransferProgress(before + b, total, name))),
                        cancellationToken).ConfigureAwait(false);
                }

                File.Move(part, local);
                File.SetLastWriteTimeUtc(local, entry.Modified.UtcDateTime);
            }
            catch
            {
                File.Delete(part);
                throw;
            }

            done = before + entry.Size;
            files++;
        }

        progress?.Report(new FileTransferProgress(total, total, ""));
        return new FileTransferResult(files, total, firstTarget ?? localFolder);
    }

    public async Task<FileTransferResult> UploadAsync(string serial, IReadOnlyList<string> localPaths, string remoteFolder,
        IProgress<FileTransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(localPaths);
        RequireStorage(remoteFolder, allowRoot: true);

        // Only the top-level names can clash: everything below goes into new folders.
        var existing = (await ListAsync(serial, remoteFolder, cancellationToken).ConfigureAwait(false))
            .Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = new List<(string Local, string Remote, bool IsDirectory, long Size)>();
        string? firstTarget = null;
        foreach (var local in localPaths)
        {
            var isDirectory = Directory.Exists(local);
            if (!isDirectory && !File.Exists(local))
            {
                throw new FileNotFoundException("The file is gone.", local);
            }

            var name = RemoteFiles.UniqueName(Path.GetFileName(local.TrimEnd(Path.DirectorySeparatorChar)), isDirectory, existing.Contains);
            if (RemoteFiles.CheckName(name) is not null)
            {
                throw new RemoteFileException(RemoteFileProblem.Unknown, $"\"{name}\" can't be used as a name on the device.");
            }

            existing.Add(name);
            var remote = RemoteFiles.Combine(remoteFolder, name);
            firstTarget ??= remote;
            if (!isDirectory)
            {
                plan.Add((local, remote, false, new FileInfo(local).Length));
                continue;
            }

            plan.Add((local, remote, true, 0));
            foreach (var item in new DirectoryInfo(local).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.System }))
            {
                var relative = Path.GetRelativePath(local, item.FullName).Replace(Path.DirectorySeparatorChar, '/');
                plan.Add((item.FullName, remote + "/" + relative, item is DirectoryInfo, item is FileInfo file ? file.Length : 0));
            }
        }

        // Folders in one go (mkdir -p takes many), then the files.
        var folders = plan.Where(p => p.IsDirectory).Select(p => RemoteFiles.Quote(p.Remote)).ToList();
        foreach (var chunk in folders.Chunk(50))
        {
            await RunCheckedAsync(serial, $"mkdir -p -- {string.Join(' ', chunk)}", cancellationToken).ConfigureAwait(false);
        }

        var total = plan.Sum(p => p.Size);
        long done = 0;
        var files = 0;
        try
        {
            foreach (var (local, remote, _, size) in plan.Where(p => !p.IsDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(local);
                var before = done;
                progress?.Report(new FileTransferProgress(done, total, name));
                try
                {
                    await using var source = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                    await shell.PushAsync(serial, source, remote,
                        progress is null ? null : new SyncProgress(b => progress.Report(new FileTransferProgress(before + b, total, name))),
                        cancellationToken, File.GetLastWriteTimeUtc(local)).ConfigureAwait(false);
                }
                catch
                {
                    // Half a file is worse than none. Not cancellable: it must run after a cancel too.
                    await shell.RunAsync(serial, $"rm -f -- {RemoteFiles.Quote(remote)}", CancellationToken.None).ConfigureAwait(false);
                    throw;
                }

                done = before + size;
                files++;
            }
        }
        finally
        {
            if (files > 0)
            {
                // Also after a cancel: whatever arrived should show up right in the gallery.
                var topLevel = plan.Where(p => RemoteFiles.Parent(p.Remote) == remoteFolder.TrimEnd('/')).Select(p => p.Remote).ToList();
                await ScanMediaAsync(serial, topLevel.Count <= 5 ? topLevel : [remoteFolder]).ConfigureAwait(false);
            }
        }

        progress?.Report(new FileTransferProgress(total, total, ""));
        return new FileTransferResult(files, total, firstTarget ?? remoteFolder);
    }

    /// <summary>
    /// Tells MediaStore to read the files (folders: everything inside) again. It indexes a pushed file the moment it is
    /// created, before the sync protocol sets the modification time, and then keeps "no date" (seen on Pixel 7 and
    /// Z Flip4: date_modified NULL, galleries show 1970). The broadcast is deprecated but still handled (Android 17).
    /// Best effort: a failed scan leaves the files as they are.
    /// </summary>
    private async Task ScanMediaAsync(string serial, IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            var uri = "file://" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
            try
            {
                await shell.RunAsync(serial, $"am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d {RemoteFiles.Quote(uri)}", CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Best effort, see above; the command log keeps the failure.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    private async Task<StorageVolume> VolumeAsync(string serial, string path, bool isInternal, string id, CancellationToken cancellationToken)
    {
        var space = RemoteFiles.ParseSpace((await shell.RunAsync(serial, $"stat -f -c '%b %f %S' {RemoteFiles.Quote(path + "/")}", cancellationToken).ConfigureAwait(false)).Output);
        return new StorageVolume(path, isInternal, id, space?.Total, space?.Free);
    }

    /// <summary>Runs a command that prints nothing on success; any output is the error.</summary>
    private async Task RunCheckedAsync(string serial, string command, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var output = (await shell.RunAsync(serial, command + " 2>&1; echo dds-exit:$?", cancellationToken, timeout).ConfigureAwait(false)).Output;
        var marker = output.LastIndexOf("dds-exit:", StringComparison.Ordinal);
        if (marker < 0 || output.AsSpan(marker + 9).Trim() is not "0")
        {
            var message = (marker < 0 ? output : output[..marker]).Trim();
            throw new RemoteFileException(RemoteFiles.Classify(message), message.Length > 0 ? message : "The command failed.");
        }
    }

    private static string Child(string folder, string name)
    {
        RequireStorage(folder, allowRoot: true);
        if (RemoteFiles.CheckName(name) is not null)
        {
            throw new ArgumentException($"\"{name}\" is not a valid name.", nameof(name));
        }

        return RemoteFiles.Combine(folder, name);
    }

    /// <summary>Everything stays inside /sdcard or /storage/&lt;volume&gt;; a volume root itself can't be renamed or deleted.</summary>
    private static void RequireStorage(string path, bool allowRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!RemoteFiles.IsSharedStorage(path, allowRoot))
        {
            throw new ArgumentException($"{path} is outside the shared storage or a storage root.", nameof(path));
        }
    }

    private static void RequireClean(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!RemoteFiles.IsClean(path))
        {
            throw new ArgumentException("Only absolute paths without relative segments are allowed.", nameof(path));
        }
    }

    /// <summary>Reports synchronously: the sync callback runs on the copy thread, the outer IProgress marshals.</summary>
    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
