using DroidDeviceStudio.Core.Devices;

namespace DroidDeviceStudio.Core.Tests;

public class GetpropTests
{
    [Fact]
    public void Parses_single_and_multi_line_values()
    {
        const string output = "[ro.product.model]: [SM-F721B]\r\n"
            + "[ro.empty]: []\r\n"
            + "[ro.multi]: [line one\r\n"
            + "line two]\r\n"
            + "garbage line\r\n"
            + "[ro.build.version.release]: [16]\r\n";

        var props = Getprop.Parse(output);

        Assert.Equal("SM-F721B", props["ro.product.model"]);
        Assert.Equal("", props["ro.empty"]);
        Assert.Equal("line one\nline two", props["ro.multi"]);
        Assert.Equal("16", props["ro.build.version.release"]);
        Assert.Equal(4, props.Count);
    }

    [Fact]
    public void Value_treats_blank_as_missing()
    {
        var props = Getprop.Parse("[a]: [ x ]\n[b]: [  ]\n");

        Assert.Equal("x", props.Value("a"));
        Assert.Null(props.Value("b"));
        Assert.Null(props.Value("missing"));
    }
}
