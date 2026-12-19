using System.Globalization;
using System.Text;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Backup;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Companion;
using DroidDeviceStudio.Core.Contacts;
using DroidDeviceStudio.Core.Files;
using Microsoft.Extensions.Logging;

namespace DroidDeviceStudio.Device;

/// <summary>What could go from <see cref="Source"/> to <see cref="Target"/>; only what the target doesn't have yet.</summary>
/// <param name="Media">Photos, videos and music missing on the target (same path).</param>
/// <param name="OtherFiles">Documents, downloads and other files missing on the target.</param>
/// <param name="FilesExisting">Files that are already on the target under the same path: left alone.</param>
/// <param name="Apps">Apps the user installed that the target lacks or has in an older version.</param>
/// <param name="AppsCurrent">Apps the target already has in the same or a newer version.</param>
/// <param name="TargetFreeBytes">Free internal storage of the target; null when unknown.</param>
public sealed record TransferPlan(
    string Source, string Target, IReadOnlyList<DeviceFile> Media, IReadOnlyList<DeviceFile> OtherFiles, int FilesExisting,
    IReadOnlyList<AppPackage> Apps, int AppsCurrent, long? TargetFreeBytes, IReadOnlyDictionary<string, string> AppLabels)
{
    public long MediaBytes => Media.Sum(f => f.Size);

    public long OtherBytes => OtherFiles.Sum(f => f.Size);
}

public sealed record TransferRequest(bool Media, bool OtherFiles, bool Apps, bool Contacts, bool Messages);

public enum TransferStage
{
    Preparing,
    Files,
    Apps,
    Messages,
    Contacts,
}

/// <param name="Done">Bytes (files), apps or attachments done so far, depending on the stage.</param>
public sealed record TransferProgress(TransferStage Stage, long Done, long Total, string? Current);

/// <param name="Skipped">Part (<see cref="BackupPart"/> name) → <see cref="SkipReasons"/> value, for the parts left out.</param>
/// <param name="ContactsImport">The target's Contacts app was opened with the contacts (null: not asked; false: no app for it).</param>
/// <param name="MessagesPath">Where the messages file was put on the target, for "SMS Backup &amp; Restore".</param>
public sealed record TransferResult(
    int FilesCopied, long BytesCopied, int FilesFailed, int AppsInstalled, IReadOnlyList<string> AppsFailed,
    int? Contacts, bool? ContactsImport, int? Sms, int? Calls, string? MessagesPath, IReadOnlyDictionary<string, string> Skipped);

public interface IDeviceTransferService
{
    /// <summary>Lists what <paramref name="source"/> has and <paramref name="target"/> lacks (files and apps).</summary>
    Task<TransferPlan> PlanAsync(string source, string target, CancellationToken cancellationToken);

    /// <summary>
    /// Copies the chosen parts of <paramref name="plan"/> over the PC, one file at a time (the PC only needs room for
    /// the largest file). Never overwrites: files that appeared on the target meanwhile are skipped. Apps come without
    /// their data. Messages are put where "SMS Backup &amp; Restore" finds them; the target's Contacts app is opened
    /// with the contacts last, because it needs a tap on the target.
    /// </summary>
    Task<TransferResult> TransferAsync(TransferPlan plan, TransferRequest request, IProgress<TransferProgress>? progress, CancellationToken cancellationToken);
}

public sealed class DeviceTransferService(
    IAdbShell shell, IFileService files, IAppService apps, IAppTransfer transfer, ICompanionService companion, IMessagesService messages,
    ILogger<DeviceTransferService> logger) : IDeviceTransferService
{
    /// <summary>After this many failed files in a row the transfer stops: a phone was unplugged or is full.</summary>
    private const int MaxFailuresInARow = 5;

    public async Task<TransferPlan> PlanAsync(string source, string target, CancellationToken cancellationToken)
    {
        var sourceFiles = await BackupService.ListStorageAsync(shell, source, MirrorPlanner.StorageRoot, cancellationToken).ConfigureAwait(false);
        var targetFiles = (await BackupService.ListStorageAsync(shell, target, MirrorPlanner.StorageRoot, cancellationToken).ConfigureAwait(false))
            .Select(f => f.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = sourceFiles.Where(f => MirrorPlanner.IsBackedUp(f.Path)).ToList();
        var missing = wanted.Where(f => !targetFiles.Contains(f.Path)).ToList();

        var sourceApps = (await apps.GetPackagesAsync(source, cancellationToken).ConfigureAwait(false)).Packages
            .Where(a => !a.IsSystem && !a.IsRemoved && a.PackageName != CompanionParsers.PackageName)
            .ToList();
        var targetApps = (await apps.GetPackagesAsync(target, cancellationToken).ConfigureAwait(false)).Packages
            .Where(a => !a.IsRemoved)
            .ToDictionary(a => a.PackageName, StringComparer.Ordinal);
        var newer = sourceApps
            .Where(a => !targetApps.TryGetValue(a.PackageName, out var there) || (there.VersionCode ?? 0) < (a.VersionCode ?? 0))
            .ToList();
        var labels = await LabelsAsync(source, cancellationToken).ConfigureAwait(false);

        long? free = null;
        try
        {
            free = (await files.GetVolumesAsync(target, cancellationToken).ConfigureAwait(false)).FirstOrDefault(v => v.IsInternal)?.FreeBytes;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation(ex, "Transfer: free space of the target unknown");
        }

        return new TransferPlan(
            source, target,
            [.. missing.Where(f => MirrorPlanner.IsMedia(f.Path))],
            [.. missing.Where(f => !MirrorPlanner.IsMedia(f.Path))],
            wanted.Count - missing.Count,
            [.. newer.OrderBy(a => labels.GetValueOrDefault(a.PackageName) ?? a.PackageName, StringComparer.CurrentCultureIgnoreCase)],
            sourceApps.Count - newer.Count,
            free,
            labels);
    }

    public async Task<TransferResult> TransferAsync(TransferPlan plan, TransferRequest request, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);
        progress?.Report(new TransferProgress(TransferStage.Preparing, 0, 0, null));
        var work = Directory.CreateTempSubdirectory("dds-transfer-");
        var skipped = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            IReadOnlyList<DeviceFile> chosen = [.. request.Media ? plan.Media : [], .. request.OtherFiles ? plan.OtherFiles : []];
            var fileResult = chosen.Count > 0
                ? await CopyFilesAsync(plan, chosen, work.FullName, progress, cancellationToken).ConfigureAwait(false)
                : default;

            var installed = 0;
            var appsFailed = new List<string>();
            if (request.Apps)
            {
                for (var i = 0; i < plan.Apps.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var app = plan.Apps[i];
                    var name = plan.AppLabels.GetValueOrDefault(app.PackageName) ?? app.PackageName;
                    progress?.Report(new TransferProgress(TransferStage.Apps, i, plan.Apps.Count, name));
                    var local = Path.Combine(work.FullName, app.PackageName + (app.Splits.Count > 1 ? ".apks" : ".apk"));
                    try
                    {
                        await transfer.ExportAsync(plan.Source, app, local, null, cancellationToken).ConfigureAwait(false);
                        await transfer.InstallAsync(plan.Target, [local], null, cancellationToken).ConfigureAwait(false);
                        installed++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Transfer: app {Package} failed", app.PackageName);
                        appsFailed.Add(name);
                    }
                    finally
                    {
                        TryDelete(local);
                    }
                }
            }

            int? sms = null;
            int? calls = null;
            string? messagesPath = null;
            if (request.Messages)
            {
                (sms, calls, messagesPath) = await CopyMessagesAsync(plan, skipped, progress, cancellationToken).ConfigureAwait(false);
            }

            int? contacts = null;
            bool? contactsImport = null;
            if (request.Contacts)
            {
                (contacts, contactsImport) = await CopyContactsAsync(plan, work.FullName, skipped, progress, cancellationToken).ConfigureAwait(false);
            }

            return new TransferResult(fileResult.Copied, fileResult.Bytes, fileResult.Failed, installed, appsFailed, contacts, contactsImport, sms, calls, messagesPath, skipped);
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task<(int Copied, long Bytes, int Failed)> CopyFilesAsync(
        TransferPlan plan, IReadOnlyList<DeviceFile> chosen, string work, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var total = chosen.Sum(f => f.Size);
        long done = 0;
        long bytes = 0;
        var copied = 0;
        var failed = 0;
        var inARow = 0;
        var created = new HashSet<string>(StringComparer.Ordinal);
        var media = new List<string>();
        var temp = Path.Combine(work, "file.part");
        progress?.Report(new TransferProgress(TransferStage.Files, 0, total, null));

        // Appeared on the target since the plan was made (e.g. a second run): never overwritten.
        var existing = (await BackupService.ListStorageAsync(shell, plan.Target, MirrorPlanner.StorageRoot, cancellationToken).ConfigureAwait(false))
            .Select(f => f.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in chosen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var before = done;
                done += file.Size;
                if (existing.Contains(file.Path))
                {
                    continue;
                }

                var parent = file.Path[..file.Path.LastIndexOf('/')];
                var name = file.Path[(file.Path.LastIndexOf('/') + 1)..];
                var pushing = false;
                try
                {
                    // Source → PC: half of the way in the progress.
                    await using (var local = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                    {
                        await shell.PullAsync(plan.Source, file.Path, local,
                            progress is null ? null : new BackupService.Reporter(b => progress.Report(new TransferProgress(TransferStage.Files, before + (b / 2), total, name))),
                            cancellationToken).ConfigureAwait(false);
                    }

                    if (created.Add(parent))
                    {
                        await shell.RunAsync(plan.Target, $"mkdir -p {RemoteFiles.Quote(parent)}", cancellationToken).ConfigureAwait(false);
                    }

                    // PC → target: the other half.
                    pushing = true;
                    await using (var local = File.OpenRead(temp))
                    {
                        await shell.PushAsync(plan.Target, local, file.Path,
                            progress is null ? null : new BackupService.Reporter(b => progress.Report(new TransferProgress(TransferStage.Files, before + ((file.Size + b) / 2), total, name))),
                            cancellationToken, file.Modified).ConfigureAwait(false);
                    }

                    copied++;
                    bytes += file.Size;
                    inARow = 0;
                    if (MirrorPlanner.IsMedia(file.Path))
                    {
                        media.Add(file.Path);
                    }
                }
                catch (Exception ex)
                {
                    // Half a file on the target is worse than none.
                    if (pushing)
                    {
                        await RemovePartialAsync(plan.Target, file.Path).ConfigureAwait(false);
                    }

                    if (ex is OperationCanceledException)
                    {
                        throw;
                    }

                    logger.LogWarning(ex, "Transfer: file skipped");
                    failed++;
                    if (++inARow >= MaxFailuresInARow)
                    {
                        throw new IOException("The transfer stopped after several failed files in a row.", ex);
                    }
                }
                finally
                {
                    TryDelete(temp);
                }

                progress?.Report(new TransferProgress(TransferStage.Files, done, total, name));
            }
        }
        finally
        {
            await BackupService.ScanMediaAsync(shell, plan.Target, media).ConfigureAwait(false);
        }

        return (copied, bytes, failed);
    }

    private async Task<(int? Sms, int? Calls, string? Path)> CopyMessagesAsync(
        TransferPlan plan, Dictionary<string, string> skipped, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new TransferProgress(TransferStage.Messages, 0, 0, null));
        int? sms = null;
        int? calls = null;
        byte[]? messagesXml = null;
        byte[]? callsXml = null;
        var nameOf = await BackupService.NameLookupAsync(messages, plan.Source, cancellationToken).ConfigureAwait(false);
        try
        {
            var (xml, smsCount, mmsCount) = await BackupService.MessagesXmlAsync(messages, plan.Source, nameOf,
                (done, total, name) => progress?.Report(new TransferProgress(TransferStage.Messages, done, total, name)), logger, cancellationToken).ConfigureAwait(false);
            messagesXml = xml;
            sms = smsCount + mmsCount;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Transfer: messages failed");
            skipped[nameof(BackupPart.Messages)] = ex is MessagesAccessException ? SkipReasons.Denied : SkipReasons.Failed;
        }

        try
        {
            (callsXml, var count) = await BackupService.CallsXmlAsync(messages, plan.Source, nameOf, cancellationToken).ConfigureAwait(false);
            calls = count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Transfer: call log failed");
            skipped[nameof(BackupPart.Calls)] = ex is MessagesAccessException ? SkipReasons.Denied : SkipReasons.Failed;
        }

        if (messagesXml is null && callsXml is null)
        {
            return (null, null, null);
        }

        var stamp = DateTimeOffset.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        await shell.RunAsync(plan.Target, $"mkdir -p {RemoteFiles.Quote(BackupService.MessagesRestoreFolder)}", cancellationToken).ConfigureAwait(false);
        if (messagesXml is not null)
        {
            await shell.PushAsync(plan.Target, new MemoryStream(messagesXml), $"{BackupService.MessagesRestoreFolder}/sms-{stamp}.xml", null, cancellationToken).ConfigureAwait(false);
        }

        if (callsXml is not null)
        {
            await shell.PushAsync(plan.Target, new MemoryStream(callsXml), $"{BackupService.MessagesRestoreFolder}/calls-{stamp}.xml", null, cancellationToken).ConfigureAwait(false);
        }

        return (sms, calls, BackupService.MessagesRestoreFolder);
    }

    private async Task<(int? Count, bool? Import)> CopyContactsAsync(
        TransferPlan plan, string work, Dictionary<string, string> skipped, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new TransferProgress(TransferStage.Contacts, 0, 0, null));
        if (!companion.IsAvailable)
        {
            skipped[nameof(BackupPart.Contacts)] = SkipReasons.Companion;
            return (null, null);
        }

        try
        {
            var list = await companion.GetContactsAsync(plan.Source, cancellationToken).ConfigureAwait(false);
            if (list.Count == 0)
            {
                return (0, null);
            }

            var ids = list.Select(c => c.Id).ToList();
            var vcards = await companion.GetVcardsAsync(plan.Source, ids,
                new Progress<int>(done => progress?.Report(new TransferProgress(TransferStage.Contacts, done, ids.Count, null))), cancellationToken).ConfigureAwait(false);
            var ordered = ids.Where(vcards.ContainsKey).Select(id => vcards[id]).ToList();
            var file = Path.Combine(work, "contacts.vcf");
            await File.WriteAllBytesAsync(file, new UTF8Encoding(false).GetBytes(ContactParsers.JoinVcards(ordered)), cancellationToken).ConfigureAwait(false);
            try
            {
                return (ordered.Count, await companion.OpenVcardImportAsync(plan.Target, file, cancellationToken).ConfigureAwait(false));
            }
            finally
            {
                TryDelete(file);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Transfer: contacts failed");
            skipped[nameof(BackupPart.Contacts)] = ex is InvalidDataException or AppOperationException ? SkipReasons.Companion : SkipReasons.Failed;
            return (null, null);
        }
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
            logger.LogInformation(ex, "Transfer: app names not available");
            return new Dictionary<string, string>();
        }
    }

    private async Task RemovePartialAsync(string serial, string path)
    {
        try
        {
            await shell.RunAsync(serial, $"rm -f {RemoteFiles.Quote(path)}", CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Best effort: the phone may be gone.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogInformation(ex, "Transfer: partial file not removed");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
