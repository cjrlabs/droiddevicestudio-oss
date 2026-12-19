using System.Text;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Contacts;
using DroidDeviceStudio.Core.Files;
using DroidDeviceStudio.Core.Messages;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Device;

/// <summary>What to back up, and where.</summary>
/// <param name="FolderNames">Folder names for a new backup (in the user's language); an existing backup keeps its own.</param>
/// <param name="Password">Encrypts contacts, messages and calls; null keeps them as readable files.</param>
public sealed record BackupRequest(
    string Root, string DeviceName, string? Manufacturer, string? Model, BackupFolderNames FolderNames,
    bool Media, bool OtherFiles, bool Apps, bool Contacts, bool Messages, string? Password, bool SdCard = false, bool Settings = false);

/// <param name="SdCardFormat">Folder for an SD card, {0} = its volume id ("SD card 1234-ABCD").</param>
public sealed record BackupFolderNames(string Storage, string Apps, string Snapshots, string SdCardFormat = "SD card {0}");

public enum BackupStage
{
    Preparing,
    Files,
    Apps,
    Contacts,
    Messages,
    Settings,
    Saving,
}

/// <param name="Done">Bytes (files), apps, contacts or attachments done so far, depending on the stage.</param>
public sealed record BackupProgress(BackupStage Stage, long Done, long Total, string? Current);

/// <summary>Why a part was left out (stored in the manifest; the app explains it).</summary>
public static class SkipReasons
{
    /// <summary>The companion app isn't available (build without it, or it couldn't be installed).</summary>
    public const string Companion = "companion";

    /// <summary>Android refused to hand out the data.</summary>
    public const string Denied = "denied";

    public const string Failed = "failed";
}

public sealed record BackupRunResult(
    string Folder, BackupSnapshot Snapshot, int FilesCopied, long BytesCopied, int FilesUnchanged, int FilesFailed, int AppsSaved, int AppsFailed);

/// <summary>What to bring back from a backup.</summary>
/// <param name="Snapshot">For contacts and messages; files and apps always come from the mirror.</param>
public sealed record RestoreRequest(BackupFolder Backup, BackupSnapshot? Snapshot, bool Files, bool Apps, bool Contacts, bool Messages, string? Password);

public enum RestoreStage
{
    Preparing,
    Files,
    Apps,
    Messages,
    Contacts,
}

public sealed record RestoreProgress(RestoreStage Stage, long Done, long Total, string? Current);

/// <param name="FilesExisting">Already on the device: never overwritten.</param>
/// <param name="AppsCurrent">Installed in the same or a newer version.</param>
/// <param name="MessagesPath">Where the messages file was put on the phone, for "SMS Backup &amp; Restore".</param>
/// <param name="ContactsImport">The Contacts app was opened with the contacts (null: not asked; false: no app for it).</param>
/// <param name="FilesNoCard">Files of an SD card that isn't in the device now: they only go back onto the same card.</param>
public sealed record RestoreResult(
    int FilesRestored, int FilesExisting, int FilesFailed, int AppsInstalled, int AppsCurrent, IReadOnlyList<string> AppsFailed,
    string? MessagesPath, bool? ContactsImport, int FilesNoCard = 0);

public interface IBackupService
{
    /// <summary>
    /// Copies new and changed files and apps into the device's backup folder and saves contacts, messages and calls
    /// in a new dated folder. Progress is saved as it goes: a cancelled backup keeps what was copied.
    /// </summary>
    Task<BackupRunResult> BackupAsync(string serial, BackupRequest request, IProgress<BackupProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Brings files that are missing on the device back to their place (never overwrites), installs apps that are
    /// missing or older, puts the messages where "SMS Backup &amp; Restore" finds them and opens the Contacts app's import.
    /// </summary>
    /// <exception cref="VaultPasswordException">Wrong password for an encrypted backup (checked before anything happens).</exception>
    Task<RestoreResult> RestoreAsync(string serial, RestoreRequest request, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Contacts, messages, calls and settings of <paramref name="snapshot"/> (file name → content), decrypted in
    /// memory only. Empty when the snapshot holds none of them.
    /// </summary>
    /// <exception cref="VaultPasswordException">Wrong password for an encrypted backup.</exception>
    Task<IReadOnlyDictionary<string, byte[]>> ReadPersonalAsync(BackupFolder folder, BackupSnapshot snapshot, string? password, CancellationToken cancellationToken);

    /// <summary>
    /// Copies the chosen files of the mirror back to their place; files already there are never overwritten, files of
    /// an SD card that isn't in the device are left out.
    /// </summary>
    Task<RestoreResult> RestoreFilesAsync(string serial, BackupFolder folder, IReadOnlyList<MirroredFile> files, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Removes one backup run's folder (contacts, messages, settings, app list) and its entry in the manifest.</summary>
    void DeleteSnapshot(BackupFolder folder, BackupSnapshot snapshot);

    /// <summary>Deletes a device's whole backup folder (only a folder with a backup manifest).</summary>
    void DeleteBackup(BackupFolder folder);

    /// <summary>The settings saved in <paramref name="snapshot"/>; null when it has none.</summary>
    /// <exception cref="VaultPasswordException">Wrong password for an encrypted backup.</exception>
    Task<Core.Settings.DeviceSettingsData?> ReadSettingsAsync(BackupFolder folder, BackupSnapshot snapshot, string? password, CancellationToken cancellationToken);
}

public sealed class BackupService(
    IAdbShell shell, IAppService apps, IAppTransfer transfer, ICompanionService companion, IMessagesService messages,
    IDeviceKeyResolver keys, IDeviceSettingsService settings, ILogger<BackupService> logger) : IBackupService
{
    /// <summary>Where restored messages go on the phone (the app searches Download).</summary>
    public const string MessagesRestoreFolder = "/sdcard/Download/DroidDevice Studio";

    private static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ManifestInterval = TimeSpan.FromSeconds(20);

    public async Task<BackupRunResult> BackupAsync(string serial, BackupRequest request, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        progress?.Report(new BackupProgress(BackupStage.Preparing, 0, 0, null));
        Directory.CreateDirectory(request.Root);
        var now = DateTimeOffset.Now;
        var key = await keys.GetAsync(serial, cancellationToken).ConfigureAwait(false);
        var folder = BackupStore.OpenOrCreate(request.Root, key, request.DeviceName, () => new BackupManifest
        {
            DeviceName = request.DeviceName,
            Created = now,
            StorageFolder = request.FolderNames.Storage,
            AppsFolder = request.FolderNames.Apps,
            SnapshotsFolder = request.FolderNames.Snapshots,
        });
        var manifest = folder.Manifest;
        manifest.DeviceName = request.DeviceName;
        manifest.Manufacturer = request.Manufacturer ?? manifest.Manufacturer;
        manifest.Model = request.Model ?? manifest.Model;

        var snapshot = new BackupSnapshot { Created = now, Encrypted = request.Password is not null };
        var personal = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        (int Copied, long Bytes, int Unchanged, int Failed) files = default;
        (int Saved, int Failed, IReadOnlyList<AppListEntry>? List) appResult = (0, 0, null);

        if (request.Media || request.OtherFiles)
        {
            files = await BackupFilesAsync(serial, folder, request, progress, cancellationToken).ConfigureAwait(false);
            snapshot.StorageFiles = manifest.Files.Count;
        }

        if (request.Apps)
        {
            try
            {
                appResult = await BackupAppsAsync(serial, folder, progress, cancellationToken).ConfigureAwait(false);
                snapshot.Apps = appResult.List?.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Backup: app list failed");
                snapshot.Skipped[nameof(BackupPart.Apps)] = SkipReasons.Failed;
            }
        }

        if (request.Contacts)
        {
            progress?.Report(new BackupProgress(BackupStage.Contacts, 0, 0, null));
            if (!companion.IsAvailable)
            {
                snapshot.Skipped[nameof(BackupPart.Contacts)] = SkipReasons.Companion;
            }
            else
            {
                try
                {
                    var contacts = await companion.GetContactsAsync(serial, cancellationToken).ConfigureAwait(false);
                    var ids = contacts.Select(c => c.Id).ToList();
                    var vcards = await companion.GetVcardsAsync(serial, ids, new Progress<int>(done => progress?.Report(new BackupProgress(BackupStage.Contacts, done, ids.Count, null))), cancellationToken).ConfigureAwait(false);
                    var ordered = ids.Where(vcards.ContainsKey).Select(id => vcards[id]).ToList();
                    personal[BackupFiles.Contacts] = new UTF8Encoding(false).GetBytes(ContactParsers.JoinVcards(ordered));
                    snapshot.Contacts = ordered.Count;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Backup: contacts failed");
                    snapshot.Skipped[nameof(BackupPart.Contacts)] = ex is InvalidDataException or AppOperationException ? SkipReasons.Companion : SkipReasons.Failed;
                }
            }
        }

        if (request.Messages)
        {
            await BackupMessagesAsync(serial, snapshot, personal, progress, cancellationToken).ConfigureAwait(false);
        }

        if (request.Settings)
        {
            progress?.Report(new BackupProgress(BackupStage.Settings, 0, 0, null));
            try
            {
                var data = await settings.ReadAsync(serial, cancellationToken).ConfigureAwait(false);
                personal[BackupFiles.Settings] = BackupStore.SettingsJson(data);
                snapshot.Settings = data.Settings.Count;
                snapshot.WifiNetworks = data.Wifi.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Backup: settings failed");
                snapshot.Skipped[nameof(BackupPart.Settings)] = SkipReasons.Failed;
            }
        }

        // Snapshot folder: written last, so a cancelled backup leaves no half snapshot.
        progress?.Report(new BackupProgress(BackupStage.Saving, 0, 0, null));
        if (personal.Count > 0 || appResult.List is not null)
        {
            var snapshotsRoot = Path.Combine(folder.Path, manifest.SnapshotsFolder);
            var name = BackupStore.SnapshotName(now, n => Directory.Exists(Path.Combine(snapshotsRoot, n)));
            snapshot.Folder = Path.Combine(manifest.SnapshotsFolder, name);
            var target = Path.Combine(folder.Path, snapshot.Folder);
            var temp = target + ".part";
            Directory.CreateDirectory(temp);
            try
            {
                if (appResult.List is { } list)
                {
                    await File.WriteAllBytesAsync(Path.Combine(temp, BackupFiles.AppList), BackupStore.AppListJson(list), cancellationToken).ConfigureAwait(false);
                }

                if (personal.Count > 0 && request.Password is { } password)
                {
                    await using var vault = new FileStream(Path.Combine(temp, BackupFiles.Vault), FileMode.CreateNew, FileAccess.Write);
                    await Task.Run(() => PersonalDataVault.Write(vault, personal, password), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    foreach (var (file, content) in personal)
                    {
                        await File.WriteAllBytesAsync(Path.Combine(temp, file), content, cancellationToken).ConfigureAwait(false);
                    }
                }

                Directory.Move(temp, target);
            }
            catch
            {
                Directory.Delete(temp, recursive: true);
                throw;
            }
        }

        snapshot.Encrypted = snapshot.Encrypted && personal.Count > 0;
        manifest.Snapshots.Add(snapshot);
        manifest.LastBackup = now;
        BackupStore.Save(folder.Path, manifest);
        return new BackupRunResult(folder.Path, snapshot, files.Copied, files.Bytes, files.Unchanged, files.Failed, appResult.Saved, appResult.Failed);
    }

    private async Task<(int Copied, long Bytes, int Unchanged, int Failed)> BackupFilesAsync(
        string serial, BackupFolder folder, BackupRequest request, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        var manifest = folder.Manifest;
        var deviceFiles = await ListStorageAsync(serial, MirrorPlanner.StorageRoot, cancellationToken).ConfigureAwait(false);
        var plans = new List<MirrorPlan> { MirrorPlanner.Plan(deviceFiles, manifest, request.Media, request.OtherFiles) };
        if (request.SdCard)
        {
            foreach (var id in await ExternalVolumesAsync(serial, cancellationToken).ConfigureAwait(false))
            {
                if (!manifest.VolumeFolders.TryGetValue(id, out var local))
                {
                    local = RemoteFiles.ToWindowsName(string.Format(System.Globalization.CultureInfo.InvariantCulture, request.FolderNames.SdCardFormat, id));
                    manifest.VolumeFolders[id] = local;
                }

                var root = "/storage/" + id;
                var cardFiles = await ListStorageAsync(serial, root, cancellationToken).ConfigureAwait(false);
                plans.Add(MirrorPlanner.Plan(cardFiles, manifest, request.Media, request.OtherFiles, root, local));
            }
        }

        var plan = new MirrorPlan([.. plans.SelectMany(p => p.Copy)], plans.Sum(p => p.Unchanged));
        var index = manifest.Files.ToDictionary(f => f.DevicePath, StringComparer.Ordinal);
        var total = plan.CopyBytes;
        long done = 0;
        var copied = 0;
        var failed = 0;
        var lastSave = DateTimeOffset.UtcNow;
        progress?.Report(new BackupProgress(BackupStage.Files, 0, total, null));
        try
        {
            foreach (var (file, localPath) in plan.Copy)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var local = Path.Combine(folder.Path, localPath);
                var part = local + ".part";
                var before = done;
                var name = Path.GetFileName(file.Path);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                    await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                    {
                        await shell.PullAsync(serial, file.Path, target,
                            progress is null ? null : new Reporter(b => progress.Report(new BackupProgress(BackupStage.Files, before + b, total, name))),
                            cancellationToken).ConfigureAwait(false);
                    }

                    File.Move(part, local, overwrite: true);
                    File.SetLastWriteTimeUtc(local, file.Modified.UtcDateTime);
                    MirrorPlanner.Record(index, file, localPath);
                    copied++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Deleted meanwhile, unreadable, or a Windows problem with this one file: the rest goes on.
                    logger.LogWarning(ex, "Backup: file skipped");
                    TryDelete(part);
                    failed++;
                }
                catch
                {
                    TryDelete(part);
                    throw;
                }

                done = before + file.Size;
                if (DateTimeOffset.UtcNow - lastSave > ManifestInterval)
                {
                    manifest.Files = [.. index.Values];
                    BackupStore.Save(folder.Path, manifest);
                    lastSave = DateTimeOffset.UtcNow;
                }
            }
        }
        finally
        {
            // Also when cancelled: the next run continues where this one stopped.
            manifest.Files = [.. index.Values.OrderBy(f => f.DevicePath, StringComparer.Ordinal)];
            BackupStore.Save(folder.Path, manifest);
        }

        return (copied, done, plan.Unchanged, failed);
    }

    private async Task<(int Saved, int Failed, IReadOnlyList<AppListEntry>? List)> BackupAppsAsync(
        string serial, BackupFolder folder, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        var manifest = folder.Manifest;
        progress?.Report(new BackupProgress(BackupStage.Apps, 0, 0, null));
        var installed = (await apps.GetPackagesAsync(serial, cancellationToken).ConfigureAwait(false)).Packages
            .Where(a => !a.IsSystem && !a.IsRemoved)
            .OrderBy(a => a.PackageName, StringComparer.Ordinal)
            .ToList();
        var labels = await LabelsAsync(serial, cancellationToken).ConfigureAwait(false);
        var saved = 0;
        var failed = 0;
        var inBackup = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < installed.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var app = installed[i];
            var label = labels.GetValueOrDefault(app.PackageName);
            progress?.Report(new BackupProgress(BackupStage.Apps, i, installed.Count, label ?? app.PackageName));
            var known = manifest.Apps.FirstOrDefault(a => a.PackageName == app.PackageName);
            if (known is not null && known.VersionCode == app.VersionCode && File.Exists(Path.Combine(folder.Path, known.LocalPath)))
            {
                inBackup.Add(app.PackageName);
                continue;
            }

            var localPath = Path.Combine(manifest.AppsFolder, app.PackageName + (app.Splits.Count > 1 ? ".apks" : ".apk"));
            var local = Path.Combine(folder.Path, localPath);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                var temp = local + ".new";
                await transfer.ExportAsync(serial, app, temp, null, cancellationToken).ConfigureAwait(false);
                File.Move(temp, local, overwrite: true);
                if (known is not null && known.LocalPath != localPath)
                {
                    TryDelete(Path.Combine(folder.Path, known.LocalPath)); // was one APK, now a bundle (or the other way)
                }

                manifest.Apps.RemoveAll(a => a.PackageName == app.PackageName);
                manifest.Apps.Add(new BackupApp(app.PackageName, label, app.VersionName, app.VersionCode, localPath, new FileInfo(local).Length));
                inBackup.Add(app.PackageName);
                saved++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Backup: app {Package} skipped", app.PackageName);
                TryDelete(local + ".new");
                failed++;
                if (known is not null && File.Exists(Path.Combine(folder.Path, known.LocalPath)))
                {
                    inBackup.Add(app.PackageName); // the older version stays
                }
            }

            BackupStore.Save(folder.Path, manifest);
        }

        var list = installed
            .Select(a => new AppListEntry(a.PackageName, labels.GetValueOrDefault(a.PackageName), a.VersionName, a.VersionCode, a.InstallerPackageName, inBackup.Contains(a.PackageName)))
            .ToList();
        return (saved, failed, list);
    }

    private async Task<IReadOnlyDictionary<string, string>> LabelsAsync(string serial, CancellationToken cancellationToken)
    {
        if (!companion.IsAvailable)
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return (await companion.GetAppsAsync(serial, null, cancellationToken).ConfigureAwait(false))
                .GroupBy(a => a.PackageName, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation(ex, "Backup: app names not available");
            return new Dictionary<string, string>();
        }
    }

    private async Task BackupMessagesAsync(string serial, BackupSnapshot snapshot, Dictionary<string, byte[]> personal, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new BackupProgress(BackupStage.Messages, 0, 0, null));
        var nameOf = await NameLookupAsync(messages, serial, cancellationToken).ConfigureAwait(false);

        try
        {
            var (xml, sms, mms) = await MessagesXmlAsync(messages, serial, nameOf, (done, total, name) => progress?.Report(new BackupProgress(BackupStage.Messages, done, total, name)), logger, cancellationToken).ConfigureAwait(false);
            personal[BackupFiles.Messages] = xml;
            snapshot.Sms = sms;
            snapshot.Mms = mms;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Backup: messages failed");
            snapshot.Skipped[nameof(BackupPart.Messages)] = ex is MessagesAccessException ? SkipReasons.Denied : SkipReasons.Failed;
        }

        try
        {
            var (xml, count) = await CallsXmlAsync(messages, serial, nameOf, cancellationToken).ConfigureAwait(false);
            personal[BackupFiles.Calls] = xml;
            snapshot.Calls = count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Backup: call log failed");
            snapshot.Skipped[nameof(BackupPart.Calls)] = ex is MessagesAccessException ? SkipReasons.Denied : SkipReasons.Failed;
        }
    }

    /// <summary>Phone number → contact name, for the names in the messages and calls files.</summary>
    internal static async Task<Func<string, string?>> NameLookupAsync(IMessagesService messages, string serial, CancellationToken cancellationToken)
    {
        var names = await messages.GetContactNamesAsync(serial, cancellationToken).ConfigureAwait(false);
        return address => MessageParsers.NumberKey(address) is { } key && names.TryGetValue(key, out var name) ? name : null;
    }

    /// <summary>All SMS and MMS (with attachments) in the format of "SMS Backup &amp; Restore".</summary>
    /// <exception cref="MessagesAccessException">Android refused the messages.</exception>
    internal static async Task<(byte[] Xml, int Sms, int Mms)> MessagesXmlAsync(
        IMessagesService messages, string serial, Func<string, string?> nameOf, Action<int, int, string?>? progress, ILogger logger, CancellationToken cancellationToken)
    {
        var sms = await messages.GetSmsAsync(serial, cancellationToken).ConfigureAwait(false);
        var mms = await messages.GetMmsAsync(serial, cancellationToken).ConfigureAwait(false);
        var participants = await messages.GetThreadParticipantsAsync(serial, cancellationToken).ConfigureAwait(false);
        var parts = mms.SelectMany(m => m.Attachments).ToList();
        var attachments = new Dictionary<long, byte[]>();
        for (var i = 0; i < parts.Count; i++)
        {
            progress?.Invoke(i, parts.Count, parts[i].DisplayName);
            try
            {
                attachments[parts[i].Id] = await messages.ReadAttachmentAsync(serial, parts[i].Id, cancellationToken).ConfigureAwait(false);
            }
            catch (MessagesAccessException ex)
            {
                logger.LogWarning(ex, "MMS attachment skipped");
            }
        }

        var xml = new UTF8Encoding(false).GetBytes(
            MessageParsers.MessagesBackupXml(sms, mms, nameOf, t => participants.GetValueOrDefault(t), id => attachments.GetValueOrDefault(id), DateTimeOffset.Now));
        return (xml, sms.Count, mms.Count);
    }

    /// <exception cref="MessagesAccessException">Android refused the call log.</exception>
    internal static async Task<(byte[] Xml, int Count)> CallsXmlAsync(IMessagesService messages, string serial, Func<string, string?> nameOf, CancellationToken cancellationToken)
    {
        var calls = await messages.GetCallsAsync(serial, cancellationToken).ConfigureAwait(false);
        return (new UTF8Encoding(false).GetBytes(MessageParsers.CallsBackupXml(calls, nameOf, DateTimeOffset.Now)), calls.Count);
    }

    // ---- Restore ----

    public async Task<RestoreResult> RestoreAsync(string serial, RestoreRequest request, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        progress?.Report(new RestoreProgress(RestoreStage.Preparing, 0, 0, null));
        var folder = request.Backup;

        // Personal data first: a wrong password stops before anything was changed on the phone.
        IReadOnlyDictionary<string, byte[]> personal = new Dictionary<string, byte[]>();
        if ((request.Contacts || request.Messages) && request.Snapshot is { Folder.Length: > 0 } snapshot)
        {
            personal = await ReadPersonalAsync(Path.Combine(folder.Path, snapshot.Folder), snapshot.Encrypted, request.Password, cancellationToken).ConfigureAwait(false);
        }

        (int Restored, int Existing, int Failed, int NoCard) files = default;
        if (request.Files)
        {
            files = await RestoreMirrorAsync(serial, folder, folder.Manifest.Files, progress, cancellationToken).ConfigureAwait(false);
        }

        var installed = 0;
        var current = 0;
        var appsFailed = new List<string>();
        if (request.Apps && folder.Manifest.Apps.Count > 0)
        {
            var onDevice = (await apps.GetPackagesAsync(serial, cancellationToken).ConfigureAwait(false)).Packages
                .Where(a => !a.IsRemoved)
                .ToDictionary(a => a.PackageName, StringComparer.Ordinal);
            var saved = folder.Manifest.Apps.OrderBy(a => a.Label ?? a.PackageName, StringComparer.CurrentCultureIgnoreCase).ToList();
            for (var i = 0; i < saved.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var app = saved[i];
                progress?.Report(new RestoreProgress(RestoreStage.Apps, i, saved.Count, app.Label ?? app.PackageName));
                if (onDevice.TryGetValue(app.PackageName, out var there) && (there.VersionCode ?? 0) >= (app.VersionCode ?? 0))
                {
                    current++;
                    continue;
                }

                var local = Path.Combine(folder.Path, app.LocalPath);
                try
                {
                    await transfer.InstallAsync(serial, [local], null, cancellationToken).ConfigureAwait(false);
                    installed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Restore: app {Package} failed", app.PackageName);
                    appsFailed.Add(app.Label ?? app.PackageName);
                }
            }
        }

        string? messagesPath = null;
        if (request.Messages && personal.TryGetValue(BackupFiles.Messages, out var xml))
        {
            progress?.Report(new RestoreProgress(RestoreStage.Messages, 0, 0, null));
            var stamp = (request.Snapshot?.Created ?? DateTimeOffset.Now).ToLocalTime().ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            await shell.RunAsync(serial, $"mkdir -p {RemoteFiles.Quote(MessagesRestoreFolder)}", cancellationToken).ConfigureAwait(false);
            messagesPath = $"{MessagesRestoreFolder}/sms-{stamp}.xml";
            await shell.PushAsync(serial, new MemoryStream(xml), messagesPath, null, cancellationToken).ConfigureAwait(false);
            if (personal.TryGetValue(BackupFiles.Calls, out var calls))
            {
                await shell.PushAsync(serial, new MemoryStream(calls), $"{MessagesRestoreFolder}/calls-{stamp}.xml", null, cancellationToken).ConfigureAwait(false);
            }
        }

        bool? contactsImport = null;
        if (request.Contacts && personal.TryGetValue(BackupFiles.Contacts, out var vcf))
        {
            progress?.Report(new RestoreProgress(RestoreStage.Contacts, 0, 0, null));
            var temp = Path.Combine(Path.GetTempPath(), $"dds-contacts-{Guid.NewGuid():N}.vcf");
            try
            {
                await File.WriteAllBytesAsync(temp, vcf, cancellationToken).ConfigureAwait(false);
                contactsImport = await companion.OpenVcardImportAsync(serial, temp, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                TryDelete(temp);
            }
        }

        return new RestoreResult(files.Restored, files.Existing, files.Failed, installed, current, appsFailed, messagesPath, contactsImport, files.NoCard);
    }

    public async Task<Core.Settings.DeviceSettingsData?> ReadSettingsAsync(BackupFolder folder, BackupSnapshot snapshot, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Settings is null || snapshot.Folder.Length == 0)
        {
            return null;
        }

        var personal = await ReadPersonalAsync(Path.Combine(folder.Path, snapshot.Folder), snapshot.Encrypted, password, cancellationToken).ConfigureAwait(false);
        return personal.TryGetValue(BackupFiles.Settings, out var json) ? BackupStore.ReadSettings(json) : null;
    }

    public Task<IReadOnlyDictionary<string, byte[]>> ReadPersonalAsync(BackupFolder folder, BackupSnapshot snapshot, string? password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Folder.Length == 0
            ? Task.FromResult<IReadOnlyDictionary<string, byte[]>>(new Dictionary<string, byte[]>())
            : ReadPersonalAsync(Path.Combine(folder.Path, snapshot.Folder), snapshot.Encrypted, password, cancellationToken);
    }

    public async Task<RestoreResult> RestoreFilesAsync(string serial, BackupFolder folder, IReadOnlyList<MirroredFile> files, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(files);
        var (restored, existing, failed, noCard) = await RestoreMirrorAsync(serial, folder, files, progress, cancellationToken).ConfigureAwait(false);
        return new RestoreResult(restored, existing, failed, 0, 0, [], null, null, noCard);
    }

    public void DeleteSnapshot(BackupFolder folder, BackupSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Folder.Length > 0)
        {
            var path = Path.GetFullPath(Path.Combine(folder.Path, snapshot.Folder));
            if (!path.StartsWith(Path.GetFullPath(folder.Path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("The snapshot folder is outside the backup.", nameof(snapshot));
            }

            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }

        folder.Manifest.Snapshots.RemoveAll(s => s.Created == snapshot.Created && s.Folder == snapshot.Folder);
        BackupStore.Save(folder.Path, folder.Manifest);
    }

    public void DeleteBackup(BackupFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (BackupStore.TryLoad(folder.Path) is not { } manifest || manifest.DeviceKey != folder.Manifest.DeviceKey)
        {
            throw new InvalidOperationException("Not a backup folder.");
        }

        Directory.Delete(folder.Path, recursive: true);
    }

    private static async Task<IReadOnlyDictionary<string, byte[]>> ReadPersonalAsync(string snapshotFolder, bool encrypted, string? password, CancellationToken cancellationToken)
    {
        if (encrypted)
        {
            await using var vault = File.OpenRead(Path.Combine(snapshotFolder, BackupFiles.Vault));
            return await Task.Run(() => PersonalDataVault.Read(vault, password ?? ""), cancellationToken).ConfigureAwait(false);
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in new[] { BackupFiles.Contacts, BackupFiles.Messages, BackupFiles.Calls, BackupFiles.Settings })
        {
            var path = Path.Combine(snapshotFolder, name);
            if (File.Exists(path))
            {
                files[name] = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            }
        }

        return files;
    }

    private async Task<(int Restored, int Existing, int Failed, int NoCard)> RestoreMirrorAsync(
        string serial, BackupFolder folder, IReadOnlyList<MirroredFile> files, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new RestoreProgress(RestoreStage.Files, 0, 0, null));

        // SD card files only go back onto the same card (same volume id); another card or none: left out.
        var cards = (await ExternalVolumesAsync(serial, cancellationToken).ConfigureAwait(false)).Select(id => "/storage/" + id).ToHashSet(StringComparer.Ordinal);
        var byRoot = files.GroupBy(f => MirrorPlanner.RootOf(f.DevicePath)).ToList();
        var onDevice = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var noCard = 0;
        var restorable = new List<MirroredFile>();
        foreach (var group in byRoot)
        {
            if (group.Key != MirrorPlanner.StorageRoot && !cards.Contains(group.Key))
            {
                noCard += group.Count();
                continue;
            }

            onDevice.UnionWith((await ListStorageAsync(serial, group.Key, cancellationToken).ConfigureAwait(false)).Select(f => f.Path));
            restorable.AddRange(group);
        }

        var missing = restorable
            .Where(f => !onDevice.Contains(f.DevicePath) && File.Exists(Path.Combine(folder.Path, f.LocalPath)))
            .ToList();
        var existing = restorable.Count - missing.Count;
        var total = missing.Sum(f => f.Size);
        long done = 0;
        var restored = 0;
        var failed = 0;
        var created = new HashSet<string>(StringComparer.Ordinal);
        var media = new List<string>();
        try
        {
            foreach (var file in missing)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var parent = file.DevicePath[..file.DevicePath.LastIndexOf('/')];
                var name = Path.GetFileName(file.LocalPath);
                var before = done;
                try
                {
                    if (created.Add(parent))
                    {
                        await shell.RunAsync(serial, $"mkdir -p {RemoteFiles.Quote(parent)}", cancellationToken).ConfigureAwait(false);
                    }

                    await using var source = File.OpenRead(Path.Combine(folder.Path, file.LocalPath));
                    await shell.PushAsync(serial, source, file.DevicePath,
                        progress is null ? null : new Reporter(b => progress.Report(new RestoreProgress(RestoreStage.Files, before + b, total, name))),
                        cancellationToken, DateTimeOffset.FromUnixTimeMilliseconds(file.ModifiedUnixMs)).ConfigureAwait(false);
                    restored++;
                    if (MirrorPlanner.IsMedia(file.DevicePath))
                    {
                        media.Add(file.DevicePath);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Restore: file skipped");
                    failed++;
                }

                done = before + file.Size;
            }
        }
        finally
        {
            await ScanMediaAsync(shell, serial, media).ConfigureAwait(false);
        }

        return (restored, existing, failed, noCard);
    }

    /// <summary>
    /// Galleries only show copied photos after a scan (same reason as in FileService). Many files: by folder. Best
    /// effort, not cancellable: it runs after the copy, also after a cancelled one.
    /// </summary>
    internal static async Task ScanMediaAsync(IAdbShell shell, string serial, IReadOnlyList<string> media)
    {
        var scan = media.Count <= 30 ? media : [.. media.Select(p => p[..p.LastIndexOf('/')]).Distinct(StringComparer.Ordinal)];
        foreach (var path in scan)
        {
            var uri = "file://" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
            try
            {
                await shell.RunAsync(serial, $"am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d {RemoteFiles.Quote(uri)}", CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Best effort.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    private Task<IReadOnlyList<DeviceFile>> ListStorageAsync(string serial, string root, CancellationToken cancellationToken)
        => ListStorageAsync(shell, serial, root, cancellationToken);

    /// <summary>Every file below <paramref name="root"/> (the backup tree: without Android/data and the like).</summary>
    internal static async Task<IReadOnlyList<DeviceFile>> ListStorageAsync(IAdbShell shell, string serial, string root, CancellationToken cancellationToken)
    {
        var output = await shell.RunAsync(serial, RemoteFiles.ListBackupTreeCommand(root), cancellationToken, ListTimeout).ConfigureAwait(false);
        return [.. RemoteFiles.ParseListing(output.Output, root)
            .Where(e => e.Kind == RemoteEntryKind.File)
            .Select(e => new DeviceFile(e.Path, e.Size, e.Modified))];
    }

    /// <summary>Ids of the SD cards / USB sticks in the device ("1234-ABCD").</summary>
    private async Task<IReadOnlyList<string>> ExternalVolumesAsync(string serial, CancellationToken cancellationToken)
        => RemoteFiles.ParseExternalVolumes((await shell.RunAsync(serial, "ls /storage", cancellationToken).ConfigureAwait(false)).Output);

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

    internal sealed class Reporter(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
