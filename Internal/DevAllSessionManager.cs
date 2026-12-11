namespace DevAll.Analytics;

/// <summary>
/// Session tracking: a UUID v4 <c>sessionId</c> plus <c>sessionStart</c> are embedded
/// in every event while a session is active.
/// </summary>
internal sealed class DevAllSessionManager
{
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private string? _sessionId;
    private DateTime? _sessionStart;

    public DevAllSessionManager(Func<DateTime> now) => _now = now;

    public string? SessionId
    {
        get { lock (_lock) return _sessionId; }
    }

    public DateTime? SessionStart
    {
        get { lock (_lock) return _sessionStart; }
    }

    public string Start()
    {
        lock (_lock)
        {
            _sessionId = Guid.NewGuid().ToString();
            _sessionStart = _now();
            return _sessionId;
        }
    }

    public void End()
    {
        lock (_lock)
        {
            _sessionId = null;
            _sessionStart = null;
        }
    }

    public void AppendTo(Dictionary<string, object?> body)
    {
        lock (_lock)
        {
            if (_sessionId is null) return;
            body["sessionId"] = _sessionId;
            body["sessionStart"] = _sessionStart is { } start ? DevAllFormat.Iso(start) : null;
        }
    }
}
