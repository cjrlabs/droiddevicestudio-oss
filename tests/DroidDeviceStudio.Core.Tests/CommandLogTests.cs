using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Privacy;

namespace DroidDeviceStudio.Core.Tests;

public class CommandLogTests
{
    private static CommandRecord Record(string command, string? serial = null)
        => new(CommandKind.Process, command, serial, DateTimeOffset.Now, TimeSpan.Zero, 0, "", "", false, null);

    [Fact]
    public void Drops_the_oldest_entries_beyond_capacity()
    {
        var log = new CommandLog(capacity: 2);
        log.Add(Record("a"));
        log.Add(Record("b"));
        log.Add(Record("c"));

        Assert.Equal(["b", "c"], log.GetEntries().Select(e => e.CommandLine));
    }

    [Fact]
    public void Filters_by_device_and_raises_Recorded()
    {
        var log = new CommandLog();
        var raised = new List<CommandRecord>();
        log.Recorded += (_, r) => raised.Add(r);

        log.Add(Record("host"));
        log.Add(Record("dev", "SERIAL1"));

        Assert.Equal("dev", Assert.Single(log.GetEntries("SERIAL1")).CommandLine);
        Assert.Equal(2, raised.Count);
    }

    [Theory]
    [InlineData("R58N12AB6Y", "R5…6Y")]
    [InlineData("abc", "****")]
    [InlineData("", "****")]
    [InlineData(null, "****")]
    public void Redacts_serials(string? serial, string expected) => Assert.Equal(expected, Redact.Serial(serial));
}
