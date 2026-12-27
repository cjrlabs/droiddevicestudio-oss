namespace DroidDeviceStudio.Core.Capabilities;

/// <summary>
/// The catalog: every feature with its requirements, in one place so the requirements are reviewable together.
/// New features add an entry here and ask <see cref="CapabilityEvaluator"/> instead of checking brands or versions
/// themselves.
/// </summary>
public static class Features
{
    // Apps
    public static readonly Capability AppList = new("apps.list", new());

    /// <summary>Shared storage (internal, SD cards): browse, copy both ways, create, rename, delete. Plain adb.</summary>
    public static readonly Capability FileBrowse = new("files.browse", new());

    /// <summary>Photos and videos from MediaStore; the adb shell may read it.</summary>
    public static readonly Capability MediaBrowse = new("media.browse", new());

    /// <summary>Previews: Android's own thumbnails, only reachable from an app (the companion).</summary>
    public static readonly Capability MediaThumbnails = new("media.thumbnails", new() { Companion = true });

    /// <summary>Delete into the system trash (MediaStore <c>is_trashed</c>), restorable in the gallery for 30 days.</summary>
    public static readonly Capability MediaTrash = new("media.trash", new() { MinSdk = 30 });

    /// <summary>Contacts list, vCard backup and import: Android hands contacts and vCards only to apps (the companion).</summary>
    public static readonly Capability ContactsBrowse = new("contacts.browse", new() { Companion = true });

    /// <summary>Factory reset from the PC: only a device admin app can ask for it (the companion). Without it, the phone's own reset screen.</summary>
    public static readonly Capability DeviceWipe = new("device.wipe", new() { Companion = true });

    /// <summary>Virtual location: only an app can be Android's mock location provider (the companion).</summary>
    public static readonly Capability VirtualLocation = new("location.virtual", new() { Companion = true });

    /// <summary>Storage speed test: only an app can drop its file from the page cache before reading it back (the companion).</summary>
    public static readonly Capability StorageSpeedTest = new("storage.speedtest", new() { Companion = true });

    /// <summary>SMS and call log: the adb shell holds READ_SMS and READ_CALL_LOG itself.</summary>
    public static readonly Capability MessagesBrowse = new("messages.browse", new());

    /// <summary>Full backup and restore. Parts needing more (contacts: companion) say so themselves.</summary>
    public static readonly Capability BackupCreate = new("backup.create", new());

    /// <summary>Real app names and icons: only the companion app can read them.</summary>
    public static readonly Capability AppLabels = new("apps.labels", new() { Companion = true });

    public static readonly Capability AppInstall = new("apps.install", new());

    /// <summary>
    /// Split APKs (several files, .apks, .xapk) are installed in a pm session whose parts are read from device paths
    /// (<c>pm install-write … PATH</c>), which pm supports from Android 7.0.
    /// </summary>
    public static readonly Capability AppInstallSplit = new("apps.install-split", new() { MinSdk = 24 });

    public static readonly Capability AppUninstall = new("apps.uninstall", new());

    public static readonly Capability AppExport = new("apps.export", new());

    public static readonly Capability AppDisable = new("apps.disable", new());

    /// <summary>System apps in the list. Expert mode only: most of them are parts of Android, not apps people know.</summary>
    public static readonly Capability SystemAppList = new("apps.system-list", new() { ExpertMode = true });

    /// <summary>
    /// <c>pm uninstall --user 0</c> on system apps. Reversible (<c>cmd package install-existing</c>), but it can break
    /// the phone until then, so expert mode only.
    /// </summary>
    public static readonly Capability SystemAppRemove = new("apps.system-remove", new() { ExpertMode = true, MinSdk = 21 });

    /// <summary>Bring back a system app removed for the user (<c>pm install-existing</c>). Same switch as removing.</summary>
    public static readonly Capability SystemAppRestore = new("apps.system-restore", new() { ExpertMode = true, MinSdk = 21 });

    /// <summary>
    /// The debloat page: ready-made lists and free choice, removing many apps at once, and restoring them. For everyone
    /// (decided 2026-12-27): the lists hold only safe packages, risky ones need a warning, and everything is restorable.
    /// <c>pm uninstall --user</c> needs Android 5.0.
    /// </summary>
    public static readonly Capability Debloat = new("apps.debloat", new() { MinSdk = 21 });

    // Device page
    public static readonly Capability Screenshot = new("device.screenshot", new());

    public static readonly Capability SecurityStatus = new("device.security-status", new());

    /// <summary>"Setup &amp; account": setup finished, screen lock type, SIM slots, management, Knox Guard, Google account (FRP).</summary>
    public static readonly Capability SetupStatus = new("device.setup-status", new());

    /// <summary>Screen mirroring and recording through scrcpy (downloaded on first use). scrcpy needs Android 5.0.</summary>
    public static readonly Capability ScreenMirror = new("device.mirror", new() { MinSdk = 21 });

    public static IReadOnlyList<Capability> All { get; } =
        [FileBrowse, MediaBrowse, MediaThumbnails, MediaTrash, ContactsBrowse, VirtualLocation, DeviceWipe, MessagesBrowse, BackupCreate, AppList, AppLabels, AppInstall, AppInstallSplit, AppUninstall, AppExport, AppDisable, SystemAppList, SystemAppRemove, SystemAppRestore, Debloat, Screenshot, SecurityStatus, SetupStatus, ScreenMirror];
}
