using DroidDeviceStudio.Core.Apps;
using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class StorageBreakdownTests
{
    private const long K = 1024;
    private const long G = 1024 * 1024 * 1024;

    [Fact]
    public void Folders_and_loose_files()
    {
        const string output = "D|2008826|Download\r\nD|4|Alarms\nD|1086530|DCIM\nD||Broken\nD|11|Android/media\nF|1000\nF|24\nF|\nD|7|My | Folder\n";

        var (folders, loose) = StorageBreakdownParsers.ParseFolders(output);

        Assert.Equal(["Download", "DCIM", "Android/media", "My | Folder", "Alarms"], folders.Select(f => f.Name));
        Assert.Equal(2008826 * K, folders[0].Bytes);
        Assert.Equal(1024, loose);
    }

    [Theory]
    [InlineData("DCIM", StorageCategory.PhotosVideos)]
    [InlineData("Pictures", StorageCategory.PhotosVideos)]
    [InlineData("Movies", StorageCategory.PhotosVideos)]
    [InlineData("Music", StorageCategory.Audio)]
    [InlineData("Recordings", StorageCategory.Audio)]
    [InlineData("Download", StorageCategory.Downloads)]
    [InlineData("Documents", StorageCategory.Documents)]
    [InlineData("Android/media", StorageCategory.AppMedia)]
    [InlineData("ROMs", StorageCategory.OtherFiles)]
    [InlineData(".thumbnails", StorageCategory.OtherFiles)]
    public void Categories(string folder, StorageCategory category) => Assert.Equal(category, StorageBreakdownParsers.CategoryOf(folder));

    [Fact]
    public void Combine_counts_the_rest_as_system()
    {
        var storage = new StorageInfo(100 * G, 60 * G, 128);
        var apps = new Dictionary<string, AppSize>
        {
            ["com.game"] = new(1 * G, 14 * G, 1 * G), // data includes the cache
            ["com.chat"] = new(G / 2, G / 2, 0),
            ["com.empty"] = new(0, 0, 0),
        };
        StorageFolder[] folders = [new("DCIM", 5 * G), new("Download", 2 * G), new("ROMs", 10 * G), new("Android/media", 3 * G / 2)];

        var result = StorageBreakdownParsers.Combine(storage, apps, folders, G / 2, fresh: true);

        Assert.Equal(16 * G, result.Categories[StorageCategory.Apps]);
        Assert.Equal(5 * G, result.Categories[StorageCategory.PhotosVideos]);
        Assert.Equal(2 * G, result.Categories[StorageCategory.Downloads]);
        Assert.Equal(3 * G / 2, result.Categories[StorageCategory.AppMedia]);
        Assert.Equal(21 * G / 2, result.Categories[StorageCategory.OtherFiles]);
        Assert.Equal(0, result.Categories[StorageCategory.Audio]);
        Assert.Equal(5 * G, result.Categories[StorageCategory.SystemAndOther]); // 40 used − 35 counted
        Assert.Equal(1 * G, result.CacheBytes);
        Assert.Equal(["com.game", "com.chat"], result.Apps.Select(a => a.PackageName));
        Assert.True(result.Fresh);
    }

    [Fact]
    public void Old_statistics_never_make_the_rest_negative()
    {
        var result = StorageBreakdownParsers.Combine(new StorageInfo(10 * G, 8 * G, 16), new Dictionary<string, AppSize> { ["a"] = new(3 * G, 0, 0) }, [], 0, fresh: false);

        Assert.Equal(0, result.Categories[StorageCategory.SystemAndOther]);
    }

    [Theory]
    [InlineData("active\n ready", true)]
    [InlineData("ready", true)]
    [InlineData("waiting", false)]
    [InlineData("unknown job", false)]
    public void Refresh_state(string state, bool running) => Assert.Equal(running, StorageBreakdownParsers.IsRefreshRunning(state));

    [Fact]
    public void Refresh_start()
    {
        Assert.True(StorageBreakdownParsers.RefreshStarted("Running job [FORCED]\n"));
        Assert.False(StorageBreakdownParsers.RefreshStarted("Could not find job 1145656139 in package android / user 0\n"));
    }
}
