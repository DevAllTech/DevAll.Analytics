namespace DevAll.Analytics;

/// <summary>
/// One debug-log entry. Replaces the Flutter debug overlay widget: the .NET SDK has no UI, so
/// entries are exposed through <see cref="DevAllDebugLog"/> and <see cref="DevAllAnalyticsOptions.OnDebugEvent"/>.
/// </summary>
/// <param name="Type">Event type name (<c>info</c>, <c>error</c>, ...), <c>http</c> for delivery results or <c>sdk</c> for diagnostics.</param>
/// <param name="Message">Human readable message.</param>
/// <param name="Success">False when the entry reports a failure.</param>
/// <param name="Timestamp">Local time of the entry.</param>
public sealed record DevAllDebugEntry(string Type, string Message, bool Success, DateTime Timestamp);

/// <summary>
/// In-memory ring buffer of recent debug entries (newest first), filled only when
/// <see cref="DevAllAnalyticsOptions.Debug"/> is enabled.
/// </summary>
public sealed class DevAllDebugLog
{
    private readonly object _lock = new();
    private readonly LinkedList<DevAllDebugEntry> _entries = new();
    private int _maxEntries = 100;

    /// <summary>Maximum number of entries kept (default 100).</summary>
    public int MaxEntries
    {
        get { lock (_lock) return _maxEntries; }
        set
        {
            lock (_lock)
            {
                _maxEntries = Math.Max(0, value);
                Trim();
            }
        }
    }

    /// <summary>Entries, newest first.</summary>
    public IReadOnlyList<DevAllDebugEntry> Entries
    {
        get { lock (_lock) return _entries.Reverse().ToList(); }
    }

    public int Count
    {
        get { lock (_lock) return _entries.Count; }
    }

    public void Clear()
    {
        lock (_lock) _entries.Clear();
    }

    internal void Add(DevAllDebugEntry entry)
    {
        lock (_lock)
        {
            _entries.AddLast(entry);
            Trim();
        }
    }

    private void Trim()
    {
        while (_entries.Count > _maxEntries) _entries.RemoveFirst();
    }
}
