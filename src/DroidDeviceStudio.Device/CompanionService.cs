using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Companion;
using DroidDeviceStudio.Core.Contacts;
using DroidDeviceStudio.Core.Location;

namespace DroidDeviceStudio.Device;

/// <summary>The companion APK this build ships with, if any.</summary>
public interface ICompanionPackage
{
    /// <summary>False for builds without the Android toolchain: companion features are then "not available".</summary>
    bool IsAvailable { get; }

    long VersionCode { get; }

    Stream Open();
}

/// <summary>
/// The APK embedded by the App project (artifacts/companion/, built by build/build-companion.ps1), with its
/// versionCode from the sidecar JSON.
/// </summary>
public sealed class EmbeddedCompanionPackage : ICompanionPackage
{
    public const string ApkResource = "DroidDeviceStudio.Companion.apk";
    public const string InfoResource = "DroidDeviceStudio.Companion.json";

    private readonly Assembly _assembly;

    public EmbeddedCompanionPackage(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        _assembly = assembly;
        using var info = assembly.GetManifestResourceStream(InfoResource);
        if (info is null || assembly.GetManifestResourceInfo(ApkResource) is null)
        {
            return;
        }

        using var doc = JsonDocument.Parse(info);
        if (doc.RootElement.TryGetProperty("versionCode", out var version) && version.TryGetInt64(out var code) && code > 0)
        {
            VersionCode = code;
            IsAvailable = true;
        }
    }

    public bool IsAvailable { get; }

    public long VersionCode { get; }

    public Stream Open() => _assembly.GetManifestResourceStream(ApkResource) ?? throw new InvalidOperationException("No companion APK in this build.");
}

/// <summary>What <see cref="ICompanionService.EnsureAsync"/> did.</summary>
public enum CompanionSetup
{
    /// <summary>Already there in the right version.</summary>
    Ready,

    /// <summary>Was missing and is now installed.</summary>
    Installed,

    /// <summary>An older version was replaced.</summary>
    Updated,
}

public interface ICompanionService
{
    bool IsAvailable { get; }

    /// <summary>
    /// Makes sure the companion of this build is installed and answers (installs or updates it over adb if needed).
    /// </summary>
    /// <exception cref="AppOperationException">Installing failed (e.g. blocked by a device policy or Play Protect).</exception>
    /// <exception cref="InvalidDataException">The companion doesn't answer or speaks another protocol.</exception>
    Task<CompanionSetup> EnsureAsync(string serial, CancellationToken cancellationToken);

    /// <summary>
    /// <c>content query</c> of a companion path ("hardware", "media/thumbs?…"); on systems without the <c>content</c>
    /// command the companion answers through a broadcast instead. Same output either way.
    /// </summary>
    Task<string> QueryAsync(string serial, string path, CancellationToken cancellationToken, TimeSpan? timeout = null);

    /// <summary>
    /// A content URI read by the companion app itself (with its media permission), for systems without the
    /// <c>content</c> command. Prints what <c>content query</c> would.
    /// </summary>
    Task<string> QueryAsAppAsync(string serial, string uri, string projection, CancellationToken cancellationToken, TimeSpan? timeout = null);

    /// <summary>
    /// Virtual location: makes the companion the mock location app and reports <paramref name="point"/> as GPS, network
    /// and fused location until <see cref="StopLocationAsync"/>. A notification on the phone shows it meanwhile.
    /// </summary>
    Task<MockLocationState> SetLocationAsync(string serial, GeoPoint point, CancellationToken cancellationToken);

    /// <summary>Back to the real location; the companion stops being the mock location app.</summary>
    Task StopLocationAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Whether a virtual location is on right now (without installing the companion).</summary>
    Task<MockLocationState> GetLocationAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Labels (and with <paramref name="iconSize"/> icons) of all apps, in the device language.</summary>
    Task<IReadOnlyList<CompanionApp>> GetAppsAsync(string serial, int? iconSize, CancellationToken cancellationToken);

    /// <summary>
    /// JPEG thumbnails (longest side <paramref name="size"/>) for MediaStore ids, fetched in pages. Missing ones are
    /// left out. Grants the companion read access to photos and videos over adb first (no prompt on the phone).
    /// </summary>
    Task<IReadOnlyDictionary<long, byte[]>> GetThumbnailsAsync(string serial, bool video, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken);

    /// <summary>All contacts, sorted like the Contacts app. Grants the companion READ_CONTACTS over adb first.</summary>
    Task<IReadOnlyList<Contact>> GetContactsAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Contact photos as JPEG (longest side <paramref name="size"/>); contacts without one are left out.</summary>
    Task<IReadOnlyDictionary<long, byte[]>> GetContactPhotosAsync(string serial, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken);

    /// <summary>Android's own vCard of each contact, fetched in pages. Progress: contacts done so far.</summary>
    Task<IReadOnlyDictionary<long, string>> GetVcardsAsync(string serial, IReadOnlyList<long> ids, IProgress<int>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the import of the phone's Contacts app with this .vcf; the user picks the account and confirms on the
    /// phone. False when the phone has no app that imports vCards.
    /// </summary>
    Task<bool> OpenVcardImportAsync(string serial, string localPath, CancellationToken cancellationToken);
}

public sealed class CompanionService(IAdbShell shell, IAppTransfer transfer, ICompanionPackage package) : ICompanionService
{
    private static readonly TimeSpan IconsTimeout = TimeSpan.FromMinutes(2);

    // One setup per device at a time: two pages asking at once must not install twice.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    // Granted once per device, permission group and app run; a reinstall of the companion loses them, but that
    // happens in EnsureAsync, which clears the flags.
    private readonly ConcurrentDictionary<(string Serial, string Group), bool> _granted = new();

    // Devices whose shell lacks "content" (AYN Thor): the companion is asked by broadcast instead.
    private readonly ConcurrentDictionary<string, bool> _noContentCommand = new(StringComparer.Ordinal);

    private static readonly TimeSpan LocationPoll = TimeSpan.FromMilliseconds(500);

    /// <summary>Matches the companion's per-call limit (60).</summary>
    private const int ThumbnailPage = 40;

    public bool IsAvailable => package.IsAvailable;

    public async Task<CompanionSetup> EnsureAsync(string serial, CancellationToken cancellationToken)
    {
        if (!package.IsAvailable)
        {
            throw new InvalidOperationException("This build has no companion APK.");
        }

        var gate = _locks.GetOrAdd(serial, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var installed = CompanionParsers.ParseInstalledVersion((await shell.RunAsync(serial,
                $"pm list packages --show-versioncode {CompanionParsers.PackageName}", cancellationToken).ConfigureAwait(false)).Output);

            var result = CompanionSetup.Ready;
            if (installed is null || installed < package.VersionCode)
            {
                await InstallAsync(serial, cancellationToken).ConfigureAwait(false);
                result = installed is null ? CompanionSetup.Installed : CompanionSetup.Updated;
            }

            var info = await GetInfoAsync(serial, cancellationToken).ConfigureAwait(false);
            if (info?.Protocol != CompanionParsers.Protocol && result == CompanionSetup.Ready)
            {
                // Same versionCode but not answering as expected (e.g. a dev build): install ours once more.
                await ReinstallAsync(serial, cancellationToken).ConfigureAwait(false);
                result = CompanionSetup.Updated;
                info = await GetInfoAsync(serial, cancellationToken).ConfigureAwait(false);
            }

            if (info?.Protocol != CompanionParsers.Protocol)
            {
                throw new InvalidDataException($"The companion answers with protocol {info?.Protocol.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, expected {CompanionParsers.Protocol}.");
            }

            if (result != CompanionSetup.Ready)
            {
                // A fresh install starts without the granted permissions.
                foreach (var key in _granted.Keys.Where(k => k.Serial == serial))
                {
                    _granted.TryRemove(key, out _);
                }
            }

            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<CompanionApp>> GetAppsAsync(string serial, int? iconSize, CancellationToken cancellationToken)
    {
        await EnsureAsync(serial, cancellationToken).ConfigureAwait(false);
        var path = iconSize is { } size ? $"apps/icons?size={size.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "apps";
        var output = await QueryAsync(serial, path, cancellationToken, iconSize is null ? null : IconsTimeout).ConfigureAwait(false);
        return CompanionParsers.ParseApps(output);
    }

    public async Task<IReadOnlyDictionary<long, byte[]>> GetThumbnailsAsync(string serial, bool video, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await EnsureAsync(serial, cancellationToken).ConfigureAwait(false);

        // Android 13+ splits the permission by type; older versions know only READ_EXTERNAL_STORAGE. pm refuses the
        // ones that don't apply ("has not requested"), which is fine.
        await GrantOnceAsync(serial, "media", ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "READ_EXTERNAL_STORAGE"], cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<long, byte[]>();
        foreach (var page in ids.Chunk(ThumbnailPage))
        {
            var path = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"media/thumbs?kind={(video ? "video" : "image")}&size={size}&ids={string.Join(',', page)}");
            var output = await QueryAsync(serial, path, cancellationToken, IconsTimeout).ConfigureAwait(false);
            foreach (var (id, jpeg) in CompanionParsers.ParseThumbnails(output))
            {
                result[id] = jpeg;
            }
        }

        return result;
    }

    private const int ContactPhotoPage = 40;

    /// <summary>Matches the companion's per-call limit (vCards with photos can be large).</summary>
    private const int VcardPage = 20;

    private const string ImportFolder = "/data/local/tmp";

    public async Task<IReadOnlyList<Contact>> GetContactsAsync(string serial, CancellationToken cancellationToken)
    {
        await PrepareContactsAsync(serial, cancellationToken).ConfigureAwait(false);
        var output = await QueryAsync(serial, "contacts", cancellationToken, IconsTimeout).ConfigureAwait(false);
        return ContactParsers.ParseContacts(CompanionParsers.ReadRows(output));
    }

    public async Task<IReadOnlyDictionary<long, byte[]>> GetContactPhotosAsync(string serial, IReadOnlyList<long> ids, int size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await PrepareContactsAsync(serial, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<long, byte[]>();
        foreach (var page in ids.Chunk(ContactPhotoPage))
        {
            var path = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"contacts/photos?size={size}&ids={string.Join(',', page)}");
            var output = await QueryAsync(serial, path, cancellationToken, IconsTimeout).ConfigureAwait(false);
            foreach (var (id, jpeg) in CompanionParsers.ParseThumbnails(output))
            {
                result[id] = jpeg;
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<long, string>> GetVcardsAsync(string serial, IReadOnlyList<long> ids, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await PrepareContactsAsync(serial, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<long, string>();
        var done = 0;
        foreach (var page in ids.Chunk(VcardPage))
        {
            var path = "contacts/vcard?ids=" + string.Join(',', page.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var output = await QueryAsync(serial, path, cancellationToken, IconsTimeout).ConfigureAwait(false);
            foreach (var (id, vcard) in ContactParsers.ParseVcards(CompanionParsers.ReadRows(output)))
            {
                result[id] = vcard;
            }

            done += page.Length;
            progress?.Report(done);
        }

        return result;
    }

    public async Task<bool> OpenVcardImportAsync(string serial, string localPath, CancellationToken cancellationToken)
    {
        await EnsureAsync(serial, cancellationToken).ConfigureAwait(false);

        // Is there an app that imports vCards? ("N activities found"; older Android without this command: just try.)
        var name = $"{Guid.NewGuid():N}.vcf";
        var handlers = await shell.RunAsync(serial,
            $"cmd package query-activities --brief -a android.intent.action.VIEW -t text/x-vcard -d content://{CompanionParsers.PackageName}.files/import/{name}",
            cancellationToken).ConfigureAwait(false);
        if (ContactParsers.CountImporters(handlers.Output) == 0)
        {
            return false;
        }

        // The Contacts app may not read /sdcard: the companion keeps the file and grants it read access (ImportFiles.kt).
        var staging = $"{ImportFolder}/dds-import-{name}";
        await using (var source = File.OpenRead(localPath))
        {
            await shell.PushAsync(serial, source, staging, null, cancellationToken).ConfigureAwait(false);
        }

        var write = await shell.RunAsync(serial,
            $"content write --uri content://{CompanionParsers.PackageName}/import/{name} < {staging} && echo dds-ok",
            cancellationToken).ConfigureAwait(false);
        if (CompanionParsers.IsContentMissing(write.Output))
        {
            // No "content" command: hand the file over through the companion's own folder.
            _noContentCommand[serial] = true;
            write = await shell.RunAsync(serial,
                $"mkdir -p {CompanionParsers.ShellFolder}/in && cp {staging} {CompanionParsers.ShellFolder}/in/{name} && {CompanionParsers.BroadcastImportCommand(name)}",
                cancellationToken).ConfigureAwait(false);
        }

        await shell.RunAsync(serial, $"rm -f {staging}", cancellationToken).ConfigureAwait(false);
        if (!write.Output.Contains("dds-ok", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The companion did not take the file: " + write.Output.Trim());
        }

        var start = await shell.RunAsync(serial,
            $"input keyevent KEYCODE_WAKEUP; am start -n {CompanionParsers.PackageName}/.ImportActivity --es name {name}",
            cancellationToken).ConfigureAwait(false);
        return start.Output.Contains("Error", StringComparison.Ordinal)
            ? throw new InvalidDataException("The import could not be opened: " + start.Output.Trim())
            : true;
    }

    public async Task<MockLocationState> SetLocationAsync(string serial, GeoPoint point, CancellationToken cancellationToken)
    {
        await EnsureAsync(serial, cancellationToken).ConfigureAwait(false);
        var package = CompanionParsers.PackageName;
        var lat = point.Latitude.ToString("R", CultureInfo.InvariantCulture);
        var lon = point.Longitude.ToString("R", CultureInfo.InvariantCulture);

        // Every time: the user can pick another mock app in the developer options in between. The notification
        // permission (Android 13+) makes the "simulated location" notice visible; older versions don't know it.
        await shell.RunAsync(serial,
            $"appops set {package} android:mock_location allow; pm grant {package} android.permission.POST_NOTIFICATIONS 2>/dev/null; " +
            $"am start-foreground-service -n {package}/.MockLocationService --es lat {lat} --es lon {lon}",
            cancellationToken).ConfigureAwait(false);

        // The service reports within a moment; it may also refuse (not the mock app).
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(LocationPoll, cancellationToken).ConfigureAwait(false);
            var state = await GetLocationAsync(serial, cancellationToken).ConfigureAwait(false);
            if (state.Error != MockLocationError.None || (state.Active && state.Point is { } p
                && Math.Abs(p.Latitude - point.Latitude) < 1e-9 && Math.Abs(p.Longitude - point.Longitude) < 1e-9))
            {
                return state;
            }
        }

        return MockLocationState.Off with { Error = MockLocationError.NotStarted };
    }

    public async Task StopLocationAsync(string serial, CancellationToken cancellationToken)
    {
        var package = CompanionParsers.PackageName;
        await shell.RunAsync(serial,
            $"am stopservice -n {package}/.MockLocationService >/dev/null 2>&1; appops set {package} android:mock_location default; true",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<MockLocationState> GetLocationAsync(string serial, CancellationToken cancellationToken)
    {
        var output = await QueryAsync(serial, "location", cancellationToken).ConfigureAwait(false);
        var state = CompanionParsers.ParseLocation(output);

        // No answer: companion not installed or too old for this, so certainly off.
        return state.Error == MockLocationError.Failed ? MockLocationState.Off : state;
    }

    public async Task<string> QueryAsync(string serial, string path, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!_noContentCommand.ContainsKey(serial))
        {
            var output = (await shell.RunAsync(serial, CompanionParsers.QueryCommand(path), cancellationToken, timeout).ConfigureAwait(false)).Output;
            if (!CompanionParsers.IsContentMissing(output))
            {
                return output;
            }

            _noContentCommand[serial] = true;
        }

        return (await shell.RunAsync(serial, CompanionParsers.BroadcastQueryCommand($"content://{CompanionParsers.PackageName}/{path}"), cancellationToken, timeout).ConfigureAwait(false)).Output;
    }

    public async Task<string> QueryAsAppAsync(string serial, string uri, string projection, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        await EnsureAsync(serial, cancellationToken).ConfigureAwait(false);
        await GrantOnceAsync(serial, "media", ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "READ_EXTERNAL_STORAGE"], cancellationToken).ConfigureAwait(false);
        return (await shell.RunAsync(serial, CompanionParsers.BroadcastQueryCommand(uri, projection), cancellationToken, timeout).ConfigureAwait(false)).Output;
    }

    private async Task PrepareContactsAsync(string serial, CancellationToken cancellationToken)
    {
        await EnsureAsync(serial, cancellationToken).ConfigureAwait(false);
        await GrantOnceAsync(serial, "contacts", ["READ_CONTACTS"], cancellationToken).ConfigureAwait(false);
    }

    private async Task GrantOnceAsync(string serial, string group, IReadOnlyList<string> permissions, CancellationToken cancellationToken)
    {
        if (_granted.TryAdd((serial, group), true))
        {
            await shell.RunAsync(serial,
                $"for p in {string.Join(' ', permissions)}; do pm grant {CompanionParsers.PackageName} android.permission.$p 2>/dev/null; done; true",
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<CompanionInfo?> GetInfoAsync(string serial, CancellationToken cancellationToken)
        => CompanionParsers.ParseInfo(await QueryAsync(serial, "info", cancellationToken).ConfigureAwait(false));

    private async Task InstallAsync(string serial, CancellationToken cancellationToken)
    {
        try
        {
            await InstallFileAsync(serial, cancellationToken).ConfigureAwait(false);
        }
        catch (AppOperationException ex) when (ApkFiles.Classify(new PmResult(false, ex.FailureCode, ex.Message)) is InstallProblem.SignatureMismatch or InstallProblem.Downgrade)
        {
            // Another key (debug build) or a newer dev build: the companion has no user data, so replace it.
            await ReinstallAsync(serial, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ReinstallAsync(string serial, CancellationToken cancellationToken)
    {
        await shell.RunAsync(serial, $"pm uninstall {CompanionParsers.PackageName}", cancellationToken).ConfigureAwait(false);
        await InstallFileAsync(serial, cancellationToken).ConfigureAwait(false);
    }

    private async Task InstallFileAsync(string serial, CancellationToken cancellationToken)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"dds-companion-{Guid.NewGuid():N}.apk");
        try
        {
            await using (var source = package.Open())
            await using (var target = File.Create(temp))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            await transfer.InstallAsync(serial, [temp], null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
