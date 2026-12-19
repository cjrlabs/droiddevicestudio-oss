using DroidDeviceStudio.Core.Media;

namespace DroidDeviceStudio.Core.Tests;

public sealed class MediaTrashTests
{
    private static MediaItem Item(long id, MediaKind kind) => new(id, kind, $"/storage/emulated/0/DCIM/Camera/{id}.jpg", $"{id}.jpg", "Camera", 1, DateTimeOffset.UnixEpoch, 0, 0, null);

    [Fact]
    public void One_update_per_item_by_id_uri()
    {
        var command = MediaParsers.TrashCommand([Item(12, MediaKind.Image), Item(34, MediaKind.Video)], trashed: true);

        Assert.Contains("content update --uri content://media/external/images/media/12 --bind is_trashed:i:1", command, StringComparison.Ordinal);
        Assert.Contains("content update --uri content://media/external/video/media/34 --bind is_trashed:i:1", command, StringComparison.Ordinal);
        Assert.DoesNotContain("--where", command, StringComparison.Ordinal);
        Assert.EndsWith("; true", command, StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_sets_the_flag_back()
        => Assert.Contains("--bind is_trashed:i:0", MediaParsers.TrashCommand([Item(12, MediaKind.Image)], trashed: false), StringComparison.Ordinal);

    [Fact]
    public void Never_an_id_less_uri()
        => Assert.DoesNotContain("content update", MediaParsers.TrashCommand([Item(0, MediaKind.Image), Item(-1, MediaKind.Video)], trashed: true), StringComparison.Ordinal);

    [Fact]
    public void Failures_are_read_from_the_marker_lines()
        => Assert.Equal(new HashSet<long> { 12, 99 }, MediaParsers.ParseTrashFailures("fail 12\r\nsomething else\nfail 99\nfail x\n"));
}
