namespace DroidDeviceStudio.Core.Commands;

/// <summary>In-memory ring buffer; the oldest records drop out once <see cref="Capacity"/> is reached.</summary>
public sealed class CommandLog : ICommandLog
{
    private readonly Queue<CommandRecord> _entries = new();
    private readonly Lock _lock = new();

    public CommandLog(int capacity = 2_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
    }

    public int Capacity { get; }

    public event EventHandler<CommandRecord>? Recorded;

    public void Add(CommandRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_lock)
        {
            if (_entries.Count == Capacity)
            {
                _entries.Dequeue();
            }

            _entries.Enqueue(record);
        }

        Recorded?.Invoke(this, record);
    }

    public IReadOnlyList<CommandRecord> GetEntries(string? serial = null)
    {
        lock (_lock)
        {
            return serial is null
                ? [.. _entries]
                : [.. _entries.Where(e => e.Serial == serial)];
        }
    }
}
