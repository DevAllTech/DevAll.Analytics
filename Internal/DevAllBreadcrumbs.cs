using System.Collections;

namespace DevAll.Analytics;

/// <summary>A single breadcrumb: a user action/event recorded for error context.</summary>
public sealed class DevAllBreadcrumb
{
    public DevAllBreadcrumb(string category, string message, DateTime timestamp, object? data = null)
    {
        Category = category;
        Message = message;
        Timestamp = timestamp;
        Data = data;
    }

    public string Category { get; }
    public string Message { get; }
    public DateTime Timestamp { get; }
    public object? Data { get; }

    internal Dictionary<string, object?> ToJson()
    {
        var json = new Dictionary<string, object?>
        {
            ["category"] = Category,
            ["message"] = Message,
            ["timestamp"] = DevAllFormat.Iso(Timestamp),
        };

        // Same rule as the Flutter SDK: omit "data" when it is null or an empty map.
        if (Data is not null && !(Data is IDictionary map && map.Count == 0))
            json["data"] = Data;

        return json;
    }
}

/// <summary>Circular buffer of recent breadcrumbs (default 50), sent along with error events.</summary>
internal sealed class DevAllBreadcrumbs
{
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private readonly LinkedList<DevAllBreadcrumb> _items = new();
    private int _max;

    public DevAllBreadcrumbs(int max, Func<DateTime> now)
    {
        _max = Math.Max(0, max);
        _now = now;
    }

    public void Add(string category, string message, object? data = null)
    {
        lock (_lock)
        {
            _items.AddLast(new DevAllBreadcrumb(category, message, _now(), data));
            Trim();
        }
    }

    public int Count
    {
        get { lock (_lock) return _items.Count; }
    }

    public void Clear()
    {
        lock (_lock) _items.Clear();
    }

    public IReadOnlyList<DevAllBreadcrumb> Snapshot()
    {
        lock (_lock) return _items.ToList();
    }

    public List<Dictionary<string, object?>> ToJsonList()
    {
        lock (_lock) return _items.Select(b => b.ToJson()).ToList();
    }

    private void Trim()
    {
        while (_items.Count > _max) _items.RemoveFirst();
    }
}
