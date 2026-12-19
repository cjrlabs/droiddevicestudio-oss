namespace DroidDeviceStudio.Backup.Tests;

public sealed class MirrorAndStoreTests : IDisposable
{
    private static readonly DateTimeOffset Time = DateTimeOffset.FromUnixTimeSeconds(1764770000);
    private readonly string _root = Directory.CreateTempSubdirectory("dds-backup-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("/sdcard/DCIM/Camera/IMG_1.jpg", true)]
    [InlineData("/sdcard/Download/Rechnung.pdf", true)]
    [InlineData("/sdcard/Android/data/com.app/files/x", false)]
    [InlineData("/sdcard/Android/media/com.whatsapp/WhatsApp/Media/a.jpg", false)]
    [InlineData("/sdcard/DCIM/.thumbnails/1.jpg", false)]
    [InlineData("/sdcard/Pictures/.trashed-1767000000-IMG_2.jpg", false)]
    [InlineData("/sdcard/Download/film.mp4.part", false)]
    [InlineData("/storage/1234-ABCD/DCIM/a.jpg", false)]
    [InlineData("/sdcard", false)]
    public void What_goes_into_the_mirror(string path, bool backedUp) => Assert.Equal(backedUp, MirrorPlanner.IsBackedUp(path));

    [Fact]
    public void Local_paths_keep_the_structure_and_fix_windows_names()
    {
        Assert.Equal(@"Interner Speicher\DCIM\Camera\IMG_1.jpg", MirrorPlanner.LocalPath("Interner Speicher", "/sdcard/DCIM/Camera/IMG_1.jpg"));
        Assert.DoesNotContain(":", MirrorPlanner.LocalPath("S", "/sdcard/Download/a:b.txt"), StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_copies_new_and_changed_files_only()
    {
        var manifest = new BackupManifest { StorageFolder = "S" };
        var index = new Dictionary<string, MirroredFile>();
        MirrorPlanner.Record(index, new DeviceFile("/sdcard/DCIM/a.jpg", 100, Time), @"S\DCIM\a.jpg");
        MirrorPlanner.Record(index, new DeviceFile("/sdcard/Download/b.pdf", 50, Time), @"S\Download\b.pdf");
        manifest.Files = [.. index.Values];

        var device = new[]
        {
            new DeviceFile("/sdcard/DCIM/a.jpg", 100, Time.AddMilliseconds(900)), // same (FAT time rounding)
            new DeviceFile("/sdcard/Download/b.pdf", 60, Time), // changed size
            new DeviceFile("/sdcard/DCIM/c.mp4", 10, Time), // new
            new DeviceFile("/sdcard/Android/data/x/y", 10, Time), // never
        };

        var plan = MirrorPlanner.Plan(device, manifest, media: true, otherFiles: true);

        Assert.Equal(1, plan.Unchanged);
        Assert.Equal(["/sdcard/Download/b.pdf", "/sdcard/DCIM/c.mp4"], plan.Copy.Select(c => c.File.Path));
        Assert.Equal(@"S\Download\b.pdf", plan.Copy[0].LocalPath); // a changed file keeps its place
        Assert.Equal(70, plan.CopyBytes);
    }

    [Fact]
    public void Plan_filters_media_and_other_files()
    {
        var device = new[] { new DeviceFile("/sdcard/DCIM/a.jpg", 1, Time), new DeviceFile("/sdcard/Download/b.pdf", 1, Time) };
        var manifest = new BackupManifest();

        Assert.Equal(["/sdcard/DCIM/a.jpg"], MirrorPlanner.Plan(device, manifest, media: true, otherFiles: false).Copy.Select(c => c.File.Path));
        Assert.Equal(["/sdcard/Download/b.pdf"], MirrorPlanner.Plan(device, manifest, media: false, otherFiles: true).Copy.Select(c => c.File.Path));
    }

    [Fact]
    public void Plan_keeps_windows_names_apart()
    {
        var device = new[] { new DeviceFile("/sdcard/Download/a:b.txt", 1, Time), new DeviceFile("/sdcard/Download/a_b.txt", 1, Time) };

        var plan = MirrorPlanner.Plan(device, new BackupManifest { StorageFolder = "S" }, media: true, otherFiles: true);

        Assert.Equal(2, plan.Copy.Select(c => c.LocalPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Device_folder_is_found_again_by_key_after_a_rename()
    {
        var first = BackupStore.OpenOrCreate(_root, DeviceKeys.From("R5CW"), "Galaxy Z Flip4", () => new BackupManifest { DeviceName = "Galaxy Z Flip4" });
        Directory.Move(first.Path, Path.Combine(_root, "Mein Handy"));

        var again = BackupStore.OpenOrCreate(_root, DeviceKeys.From("R5CW"), "Galaxy Z Flip4", () => new BackupManifest());
        var other = BackupStore.OpenOrCreate(_root, DeviceKeys.From("OTHER"), "Mein Handy", () => new BackupManifest());

        Assert.Equal(Path.Combine(_root, "Mein Handy"), again.Path);
        Assert.Equal(Path.Combine(_root, "Mein Handy (2)"), other.Path);
        Assert.Equal(2, BackupStore.List(_root).Count);
    }

    [Fact]
    public void Manifest_round_trip_and_no_serial_on_disk()
    {
        var folder = BackupStore.OpenOrCreate(_root, DeviceKeys.From("R5CWA1B2C3D"), "Pixel 7", () => new BackupManifest { DeviceName = "Pixel 7", Created = Time });
        folder.Manifest.Snapshots.Add(new BackupSnapshot { Folder = @"Stände\x", Encrypted = true, Contacts = 3, Skipped = { ["Contacts"] = "no companion" } });
        folder.Manifest.Apps.Add(new BackupApp("com.example", "Example", "1.0", 1, @"Apps\com.example.apk", 10));
        BackupStore.Save(folder.Path, folder.Manifest);

        var back = BackupStore.TryLoad(folder.Path)!;
        var text = File.ReadAllText(Path.Combine(folder.Path, BackupManifest.FileName));

        Assert.Equal(("Pixel 7", 3, true, "no companion"), (back.DeviceName, back.Snapshots[0].Contacts, back.Snapshots[0].Encrypted, back.Snapshots[0].Skipped["Contacts"]));
        Assert.Equal("com.example", Assert.Single(back.Apps).PackageName);
        Assert.DoesNotContain("R5CWA1B2C3D", text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(folder.Path, BackupManifest.FileName + ".tmp")));
    }

    [Fact]
    public void Broken_manifest_is_skipped()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Kaputt"));
        File.WriteAllText(Path.Combine(_root, "Kaputt", BackupManifest.FileName), "{ nope");

        Assert.Empty(BackupStore.List(_root));
    }

    [Fact]
    public void Names()
    {
        Assert.Equal("Galaxy Z Flip4", BackupStore.SafeName("Galaxy Z Flip4"));
        Assert.Equal("A_B", BackupStore.SafeName("A/B"));
        Assert.Equal("Android", BackupStore.SafeName(" . "));
        var time = new DateTimeOffset(2026, 12, 3, 15, 40, 12, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 3)));
        Assert.Equal("2026-12-03 15-40", BackupStore.SnapshotName(time, _ => false));
        Assert.Equal("2026-12-03 15-40-12", BackupStore.SnapshotName(time, _ => true));
    }

    [Fact]
    public void App_list_round_trip()
    {
        var json = BackupStore.AppListJson([new AppListEntry("com.a", "A", "1", 1, "com.android.vending", true)]);

        Assert.Equal("com.android.vending", Assert.Single(BackupStore.ReadAppList(json)).Installer);
    }

    [Theory]
    [InlineData("/storage/1234-ABCD/DCIM/Camera/a.jpg", true)]
    [InlineData("/storage/1234-ABCD/Music/b.mp3", true)]
    [InlineData("/storage/1234-ABCD/Android/data/x", false)]
    [InlineData("/storage/1234-ABCD/LOST.DIR/1", false)]
    [InlineData("/storage/1234-ABCD/System Volume Information/x", false)]
    [InlineData("/storage/1234-ABCD/.hidden/x", false)]
    [InlineData("/storage/5678-EF01/DCIM/a.jpg", false)]
    public void Sd_card_follows_the_same_rules(string path, bool backedUp)
        => Assert.Equal(backedUp, MirrorPlanner.IsBackedUp(path, "/storage/1234-ABCD"));

    [Theory]
    [InlineData("/sdcard/DCIM/a.jpg", "/sdcard")]
    [InlineData("/storage/1234-ABCD/DCIM/a.jpg", "/storage/1234-ABCD")]
    [InlineData("/storage/emulated/0/DCIM/a.jpg", "/sdcard")]
    public void Root_of_a_mirrored_file(string path, string root) => Assert.Equal(root, MirrorPlanner.RootOf(path));

    [Fact]
    public void Sd_card_files_go_into_their_own_folder_and_share_the_index()
    {
        var manifest = new BackupManifest { StorageFolder = "S" };
        var index = new Dictionary<string, MirroredFile>(StringComparer.Ordinal);
        MirrorPlanner.Record(index, new DeviceFile("/sdcard/DCIM/a.jpg", 100, Time), @"S\DCIM\a.jpg");
        manifest.Files = [.. index.Values];

        var plan = MirrorPlanner.Plan(
            [new DeviceFile("/storage/1234-ABCD/DCIM/a.jpg", 100, Time), new DeviceFile("/storage/1234-ABCD/Music/b.mp3", 5, Time)],
            manifest, media: true, otherFiles: false, "/storage/1234-ABCD", "SD card 1234-ABCD");

        var (file, local) = Assert.Single(plan.Copy);
        Assert.Equal("/storage/1234-ABCD/DCIM/a.jpg", file.Path);
        Assert.Equal(@"SD card 1234-ABCD\DCIM\a.jpg", local);
    }
}
