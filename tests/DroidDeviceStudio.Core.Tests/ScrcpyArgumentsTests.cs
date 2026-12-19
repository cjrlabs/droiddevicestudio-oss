using DroidDeviceStudio.Core.Mirroring;

namespace DroidDeviceStudio.Core.Tests;

public class ScrcpyArgumentsTests
{
    [Fact]
    public void Defaults_mirror_with_sound_and_keep_the_device_awake()
    {
        Assert.Equal(
            ["--serial=R58N12AB6Y", "--window-title=Galaxy Z Flip4", "--stay-awake"],
            ScrcpyArguments.Build("R58N12AB6Y", new MirrorOptions("Galaxy Z Flip4")));
    }

    [Fact]
    public void Options_add_their_switches()
    {
        var arguments = ScrcpyArguments.Build("x", new MirrorOptions("Pixel 7", Audio: false, ScreenOff: true, RecordPath: @"C:\Videos\a b.mp4"));

        Assert.Equal(["--serial=x", "--window-title=Pixel 7", "--stay-awake", "--no-audio", "--turn-screen-off", @"--record=C:\Videos\a b.mp4"], arguments);
    }

    [Fact]
    public void Quality_limits_size_rate_and_frames()
    {
        Assert.Contains("--max-size=1920", ScrcpyArguments.Build("x", new MirrorOptions("t", Quality: MirrorQuality.FullHd)));
        Assert.Equal(
            ["--max-size=1280", "--video-bit-rate=4M", "--max-fps=30"],
            ScrcpyArguments.Build("x", new MirrorOptions("t", Quality: MirrorQuality.Saver)).Skip(3));
    }

    [Fact]
    public void Saved_window_is_passed_and_negative_positions_are_fine()
    {
        // A monitor left of the main one has negative coordinates.
        var arguments = ScrcpyArguments.Build("x", new MirrorOptions("t", Window: new WindowBounds(-1500, 40, 420, 900)));

        Assert.Equal(["--window-x=-1500", "--window-y=40", "--window-width=420", "--window-height=900"], arguments.Skip(3));
        Assert.Equal(3, ScrcpyArguments.Build("x", new MirrorOptions("t", Window: new WindowBounds(0, 0, 0, 0))).Count);
    }

    [Theory]
    [InlineData(0, MirrorEnd.Closed)]
    [InlineData(2, MirrorEnd.Disconnected)]
    [InlineData(1, MirrorEnd.Failed)]
    [InlineData(-1073741819, MirrorEnd.Failed)]
    public void Exit_codes(int code, MirrorEnd expected) => Assert.Equal(expected, ScrcpyArguments.Classify(code));

    [Fact]
    public void Last_error_line_is_the_reason()
    {
        const string output = "INFO: scrcpy 5.0.1\r\nERROR: Could not find any ADB device\r\nINFO: x\r\nERROR: Server connection failed\r\n";

        Assert.Equal("Server connection failed", ScrcpyArguments.LastError(output));
        Assert.Null(ScrcpyArguments.LastError("INFO: fine\n"));
    }
}
