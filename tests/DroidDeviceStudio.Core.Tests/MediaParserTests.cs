using DroidDeviceStudio.Core.Media;

namespace DroidDeviceStudio.Core.Tests;

public class MediaParserTests
{
    // Shape from a Z Flip4 (Android 16); names and values made up. Row 1 has ", " inside the name, row 2 no date
    // taken (Twitter downloads), row 3 sits on an SD card, row 4 belongs to a second user (not ours).
    private const string Images = """
        Row: 0 _id=1000001521, _data=/storage/emulated/0/DCIM/Camera/20261018_183504.jpg, _display_name=20261018_183504.jpg, bucket_display_name=Camera, _size=751797, datetaken=1792341304120, date_modified=1792341304, width=1080, height=2640, date_added=1700000000
        Row: 1 _id=1000001446, _data=/storage/emulated/0/Pictures/Urlaub, Teil 2/Strand, Abend.jpg, _display_name=Strand, Abend.jpg, bucket_display_name=Urlaub, Teil 2, _size=2843093, datetaken=1790260845609, date_modified=1790260845, width=4000, height=2018, date_added=1700000000
        Row: 2 _id=1000000144, _data=/storage/emulated/0/Pictures/Twitter/20250209_233800.jpg, _display_name=20250209_233800.jpg, bucket_display_name=Twitter, _size=932765, datetaken=NULL, date_modified=1739140680, width=NULL, height=NULL, date_added=1700000000
        Row: 3 _id=7, _data=/storage/1A2B-3C4D/DCIM/img.png, _display_name=img.png, bucket_display_name=DCIM, _size=10, datetaken=0, date_modified=5, width=1, height=1, date_added=1700000000
        Row: 4 _id=8, _data=/storage/emulated/10/DCIM/other.jpg, _display_name=other.jpg, bucket_display_name=DCIM, _size=10, datetaken=1, date_modified=1, width=1, height=1, date_added=1700000000
        Row: 5 _id=9, _data=/storage/emulated/0/x.jpg, _display_name=broken
        """;

    [Fact]
    public void Images_with_commas_missing_values_and_volumes()
    {
        var items = MediaParsers.Parse(Images, MediaKind.Image);

        Assert.Equal([1000001521L, 1000001446L, 1000000144L, 7L], items.Select(i => i.Id));
        Assert.Equal("/sdcard/DCIM/Camera/20261018_183504.jpg", items[0].Path);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1792341304120), items[0].Date);
        Assert.Equal((1080, 2640), (items[0].Width, items[0].Height));

        Assert.Equal("Strand, Abend.jpg", items[1].Name);
        Assert.Equal("Urlaub, Teil 2", items[1].Album);
        Assert.Equal("/sdcard/Pictures/Urlaub, Teil 2/Strand, Abend.jpg", items[1].Path);

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1739140680), items[2].Date); // no date taken → modified
        Assert.Equal(0, items[2].Width);

        Assert.Equal("/storage/1A2B-3C4D/DCIM/img.png", items[3].Path);
        Assert.All(items, i => Assert.Equal(MediaKind.Image, i.Kind));
        Assert.All(items, i => Assert.Null(i.Duration));
    }

    [Fact]
    public void Freshly_pushed_file_without_dates_uses_date_added()
    {
        // Real case (Pixel 7): MediaStore indexed the pushed file before its modification time was set.
        const string output = "Row: 0 _id=21, _data=/storage/emulated/0/Pictures/DroidDevice Studio/a.jpg, _display_name=a.jpg, bucket_display_name=DroidDevice Studio, _size=2843093, datetaken=NULL, date_modified=NULL, width=4000, height=2018, date_added=1796302377\n";

        var item = Assert.Single(MediaParsers.Parse(output, MediaKind.Image));

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796302377), item.Date);
    }

    [Fact]
    public void Videos_have_a_duration()
    {
        const string output = "Row: 0 _id=3, _data=/storage/emulated/0/DCIM/Camera/v.mp4, _display_name=v.mp4, bucket_display_name=Camera, _size=9000000, datetaken=1792341304120, date_modified=1792341304, width=1920, height=1080, date_added=1700000000, duration=65432\n";

        var video = Assert.Single(MediaParsers.Parse(output, MediaKind.Video));

        Assert.Equal(TimeSpan.FromMilliseconds(65432), video.Duration);
        Assert.Equal(MediaKind.Video, video.Kind);
    }

    [Theory]
    [InlineData("No result found.\n")]
    [InlineData("")]
    [InlineData("Error while accessing provider:media\njava.lang.SecurityException\n")]
    public void Nothing(string output) => Assert.Empty(MediaParsers.Parse(output, MediaKind.Image));

    [Fact]
    public void Query_uses_only_old_columns()
    {
        Assert.Equal(
            "content query --uri content://media/external/video/media --projection _id:_data:_display_name:bucket_display_name:_size:datetaken:date_modified:width:height:date_added:duration",
            MediaParsers.QueryCommand(MediaKind.Video));
    }

    [Theory]
    [InlineData("IMG_1.JPG", true)]
    [InlineData("clip.mov", true)]
    [InlineData("photo.heic", true)]
    [InlineData("doc.pdf", false)]
    [InlineData("noext", false)]
    public void Media_files(string name, bool expected) => Assert.Equal(expected, MediaParsers.IsMediaFile(name));
}
