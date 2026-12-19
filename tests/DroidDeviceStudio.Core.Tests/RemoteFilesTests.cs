using DroidDeviceStudio.Core.Files;

namespace DroidDeviceStudio.Core.Tests;

public class RemoteFilesTests
{
    // Real output from a Z Flip4 (One UI, Android 16) for a test folder; names chosen to break naive parsing.
    private const string Listing = """
        81b0|0|1796295617|/sdcard/Download/dds test/a b.txt
        81b0|6|1796295617|/sdcard/Download/dds test/ümlaut $x.txt
        81b0|0|1796295617|/sdcard/Download/dds test/.hidden
        45f8|3452|1796295719|/sdcard/Download/dds test/Sub dir
        81b0|5000000000|1796295617|/sdcard/Download/dds test/big|file.bin
        dds-exit:0
        """;

    [Fact]
    public void Listing_with_spaces_umlauts_hidden_and_big_files()
    {
        var entries = RemoteFiles.ParseListing(Listing, "/sdcard/Download/dds test");

        Assert.Equal(["a b.txt", "ümlaut $x.txt", ".hidden", "Sub dir", "big|file.bin"], entries.Select(e => e.Name));
        Assert.True(entries[2].IsHidden);
        Assert.Equal(RemoteEntryKind.Directory, entries[3].Kind);
        Assert.Equal(0, entries[3].Size); // folder sizes from stat mean nothing
        Assert.Equal(5_000_000_000, entries[4].Size);
        Assert.Equal("/sdcard/Download/dds test/Sub dir", entries[3].Path);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796295617), entries[0].Modified);
    }

    [Fact]
    public void Folder_given_with_trailing_slash_or_double_slashes()
    {
        var entries = RemoteFiles.ParseListing("41f9|3452|1|/sdcard//DCIM\ndds-exit:0\n", "/sdcard/");

        Assert.Equal("/sdcard/DCIM", Assert.Single(entries).Path);
    }

    [Fact]
    public void Tree_listing_keeps_sub_paths()
    {
        var entries = RemoteFiles.ParseListing("45f8|3452|1|/sdcard/A/B\n81b0|3|1|/sdcard/A/B/c.txt\ndds-exit:0\n", "/sdcard/A");

        Assert.Equal(["/sdcard/A/B", "/sdcard/A/B/c.txt"], entries.Select(e => e.Path));
        Assert.Equal("c.txt", entries[1].Name);
    }

    [Fact]
    public void Empty_folder()
    {
        Assert.Empty(RemoteFiles.ParseListing("dds-exit:0\n", "/sdcard/Empty"));
    }

    [Theory]
    [InlineData("find: '/sdcard/nope/': No such file or directory\ndds-exit:1\n", RemoteFileProblem.NotFound)]
    [InlineData("find: /data/: Permission denied\ndds-exit:1\n", RemoteFileProblem.AccessDenied)]
    [InlineData("error: closed\n", RemoteFileProblem.Unknown)]
    public void Unreadable_folder_throws(string output, RemoteFileProblem problem)
    {
        var ex = Assert.Throws<RemoteFileException>(() => RemoteFiles.ParseListing(output, "/sdcard/x"));

        Assert.Equal(problem, ex.Problem);
    }

    [Fact]
    public void Single_unreadable_entry_is_skipped()
    {
        const string output = "81b0|1|1|/sdcard/x/ok.txt\nstat: '/sdcard/x/broken': No such file or directory\ndds-exit:1\n";

        Assert.Equal("ok.txt", Assert.Single(RemoteFiles.ParseListing(output, "/sdcard/x")).Name);
    }

    [Fact]
    public void Quote_keeps_everything_literal()
    {
        Assert.Equal("'it'\\''s $HOME `x`'", RemoteFiles.Quote("it's $HOME `x`"));
        Assert.Contains("find '/sdcard/it'\\''s/' -mindepth 1 -maxdepth 1", RemoteFiles.ListCommand("/sdcard/it's"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/sdcard/Download/a.txt", "/sdcard/Download")]
    [InlineData("/sdcard/Download/", "/sdcard")]
    [InlineData("/sdcard", "/")]
    [InlineData("/", "/")]
    public void Parent(string path, string parent) => Assert.Equal(parent, RemoteFiles.Parent(path));

    [Theory]
    [InlineData("/sdcard/DCIM", "/sdcard", true)]
    [InlineData("/sdcard", "/sdcard/", true)]
    [InlineData("/sdcardX/a", "/sdcard", false)]
    [InlineData("/storage/1A2B-3C4D/x", "/sdcard", false)]
    public void Inside(string path, string root, bool inside) => Assert.Equal(inside, RemoteFiles.IsInside(path, root));

    [Theory]
    [InlineData("Urlaub 2026", null)]
    [InlineData("Ärger & Freude (1).jpg", null)]
    [InlineData(".nomedia", null)]
    [InlineData("", NameProblem.Empty)]
    [InlineData("   ", NameProblem.Empty)]
    [InlineData("..", NameProblem.InvalidCharacters)]
    [InlineData("a/b", NameProblem.InvalidCharacters)]
    [InlineData("x|y.txt", NameProblem.InvalidCharacters)]
    [InlineData("what?", NameProblem.InvalidCharacters)]
    public void Names(string name, NameProblem? problem) => Assert.Equal(problem, RemoteFiles.CheckName(name));

    [Fact]
    public void Name_too_long_counts_bytes()
    {
        Assert.Null(RemoteFiles.CheckName(new string('a', 255)));
        Assert.Equal(NameProblem.TooLong, RemoteFiles.CheckName(new string('ä', 128))); // 256 bytes
    }

    [Theory]
    [InlineData("photo.jpg", false, "photo (3).jpg")]
    [InlineData("Folder.v2", true, "Folder.v2 (3)")]
    [InlineData(".hidden", false, ".hidden (3)")]
    public void Unique_names(string name, bool isDirectory, string expected)
    {
        HashSet<string> taken = [name, isDirectory || name.StartsWith('.') ? name + " (2)" : "photo (2).jpg"];

        Assert.Equal(expected, RemoteFiles.UniqueName(name, isDirectory, taken.Contains));
    }

    [Theory]
    [InlineData("normal.txt", "normal.txt")]
    [InlineData("a:b*c?.txt", "a_b_c_.txt")]
    [InlineData("trailing. ", "trailing")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("...", "_")]
    public void Windows_names(string name, string expected) => Assert.Equal(expected, RemoteFiles.ToWindowsName(name));

    [Fact]
    public void External_volumes_and_space()
    {
        Assert.Equal(["1A2B-3C4D"], RemoteFiles.ParseExternalVolumes("emulated\nself\n1A2B-3C4D\n"));
        Assert.Empty(RemoteFiles.ParseExternalVolumes("emulated\nself\n"));
        Assert.Equal((27308787L * 4096, 20699379L * 4096), RemoteFiles.ParseSpace("27308787 20699379 4096\n"));
        Assert.Null(RemoteFiles.ParseSpace("stat: nope"));
    }

    [Theory]
    [InlineData("/sdcard", true, true)]
    [InlineData("/sdcard", false, false)]
    [InlineData("/sdcard/DCIM/a.jpg", false, true)]
    [InlineData("/storage/1234-ABCD", true, true)]
    [InlineData("/storage/1234-ABCD", false, false)]
    [InlineData("/storage/1234-ABCD/x", false, true)]
    [InlineData("/storage/emulated/0", true, false)]
    [InlineData("/system/app", true, false)]
    [InlineData("/", true, false)]
    [InlineData("/sdcard/../system", true, false)]
    [InlineData("sdcard/DCIM", true, false)]
    public void Writes_stay_inside_the_shared_storage(string path, bool allowRoot, bool expected)
        => Assert.Equal(expected, RemoteFiles.IsSharedStorage(path, allowRoot));

    [Fact]
    public void Reading_takes_any_clean_absolute_path_but_never_whole_kernel_folders()
    {
        Assert.True(RemoteFiles.IsClean("/"));
        Assert.True(RemoteFiles.IsClean("/system/build.prop"));
        Assert.False(RemoteFiles.IsClean("/system/../data"));
        Assert.False(RemoteFiles.IsClean("relative/path"));
        Assert.False(RemoteFiles.IsClean(""));

        Assert.True(RemoteFiles.IsPseudoFileSystem("/proc"));
        Assert.True(RemoteFiles.IsPseudoFileSystem("/sys/class"));
        Assert.True(RemoteFiles.IsPseudoFileSystem("/dev"));
        Assert.False(RemoteFiles.IsPseudoFileSystem("/system"));
        Assert.False(RemoteFiles.IsPseudoFileSystem("/devices"));
    }
}
