namespace DevAll.Analytics;

/// <summary>
/// Sliding one-minute window limiter. Events over the limit are silently dropped.
/// A limit of 0 (or less) disables rate limiting.
/// </summary>
internal sealed class DevAllRateLimiter
{
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private readonly List<DateTime> _timestamps = new();
    private readonly int _maxEventsPerMinute;

    public DevAllRateLimiter(int maxEventsPerMinute, Func<DateTime> now)
    {
        _maxEventsPerMinute = maxEventsPerMinute;
        _now = now;
    }

    public int CurrentCount
    {
        get { lock (_lock) return _timestamps.Count; }
    }

    /// <summary>True when the event is allowed; false when it must be dropped.</summary>
    public bool AllowEvent()
    {
        if (_maxEventsPerMinute <= 0) return true;

        lock (_lock)
        {
            var now = _now();
            var cutoff = now - TimeSpan.FromMinutes(1);
            _timestamps.RemoveAll(t => t < cutoff);

            if (_timestamps.Count >= _maxEventsPerMinute) return false;

            _timestamps.Add(now);
            return true;
        }
    }
}
