using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class StorageCleanupTests
{
    private const string Output = """
        @@dds:files
        2054965509|1764000000|/sdcard/Download/game-data.zip
        83000000|1764000100|/sdcard/Download/app-release.apk
        1200000|1764000200|/sdcard/Download/small.APK
        60000000|1764000300|/sdcard//DCIM/Camera/VID_1.mp4
        40000000|1764000400|/sdcard/Movies/below-limit.mp4
        broken line
        12|x|/sdcard/bad
        @@dds:thumbnails
        125000|/sdcard/DCIM/.thumbnails
        0|/sdcard/Pictures/.thumbnails
        """;

    [Fact]
    public void Scan_sorts_files_into_installation_and_large_files()
    {
        var scan = StorageCleanupParsers.ParseScan(Output.Replace("\n", "\r\n", StringComparison.Ordinal));

        Assert.Equal(["app-release.apk", "small.APK"], scan.Apks.Select(f => f.Name));
        Assert.Equal(["game-data.zip", "VID_1.mp4"], scan.LargeFiles.Select(f => f.Name));
        Assert.Equal("/sdcard/DCIM/Camera/VID_1.mp4", scan.LargeFiles[1].Path);
        Assert.Equal("DCIM/Camera", scan.LargeFiles[1].Folder);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1764000000), scan.LargeFiles[0].Modified);
        Assert.Equal([new ThumbnailFolder("/sdcard/DCIM/.thumbnails", 125000 * 1024)], scan.Thumbnails);
        Assert.Equal(125000 * 1024, scan.ThumbnailBytes);
    }

    [Fact]
    public void Scan_of_an_empty_storage() => Assert.Equal(0, StorageCleanupParsers.ParseScan("@@dds:files\n@@dds:thumbnails\n").ThumbnailBytes);

    [Theory]
    [InlineData("", true)]
    [InlineData("\n", true)]
    [InlineData("Error: java.lang.SecurityException: ...", false)]
    [InlineData("Exception occurred while executing 'trim-caches':", false)]
    public void Trim_result(string output, bool ok) => Assert.Equal(ok, StorageCleanupParsers.TrimSucceeded(output));

    [Fact]
    public void Scan_command_skips_android_and_hidden_folders()
    {
        Assert.Contains("-path /sdcard/Android -o -name '.*' \\) -prune", StorageCleanupParsers.ScanCommand, StringComparison.Ordinal);
        Assert.Contains("-size +48828k", StorageCleanupParsers.ScanCommand, StringComparison.Ordinal);
    }
}
