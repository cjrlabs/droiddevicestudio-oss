namespace DroidDeviceStudio.Core.Commands;

/// <summary>Collects every executed command for "Show details" and the expert console.</summary>
public interface ICommandLog
{
    /// <summary>Raised on the thread that ran the command; UI subscribers marshal themselves.</summary>
    event EventHandler<CommandRecord>? Recorded;

    void Add(CommandRecord record);

    /// <summary>Snapshot, oldest first.</summary>
    IReadOnlyList<CommandRecord> GetEntries(string? serial = null);
}
