namespace Diagnostic.Core;

public enum ConnectionLogLevel
{
    Info,
    Warning,
    Error,
}

public sealed record ConnectionLogEntry(
    DateTimeOffset TimestampUtc, ConnectionLogLevel Level, string Event, string Message);

/// <summary>
/// The latest connection events and errors, kept in memory for display (the newest entries; older ones are dropped).
/// Thread-safe. <see cref="EntryAdded"/> is raised on the thread that adds the entry.
/// </summary>
public sealed class ConnectionLog
{
    private readonly object _gate = new();
    private readonly Queue<ConnectionLogEntry> _entries = new();
    private readonly int _capacity;
    private readonly TimeProvider _time;

    public ConnectionLog(int capacity = 500, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
        _time = timeProvider ?? TimeProvider.System;
    }

    public event EventHandler<ConnectionLogEntry>? EntryAdded;

    public IReadOnlyList<ConnectionLogEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public void Add(ConnectionLogLevel level, string eventName, string message)
    {
        var entry = new ConnectionLogEntry(_time.GetUtcNow(), level, eventName, message);
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity)
            {
                _entries.Dequeue();
            }
        }

        EntryAdded?.Invoke(this, entry);
    }
}
