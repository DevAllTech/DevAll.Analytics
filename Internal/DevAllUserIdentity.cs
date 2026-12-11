namespace DevAll.Analytics;

/// <summary>
/// Holds the identified user so every event carries <c>userId</c>/<c>userTraits</c>
/// (same wire fields as the Flutter SDK).
/// </summary>
internal sealed class DevAllUserIdentity
{
    private readonly object _lock = new();
    private string? _userId;
    private Dictionary<string, object?> _traits = new();

    public string? UserId
    {
        get { lock (_lock) return _userId; }
    }

    public void Identify(string userId, IDictionary<string, object?>? traits)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("userId must not be empty.", nameof(userId));

        lock (_lock)
        {
            _userId = userId;
            _traits = traits is null ? new() : new Dictionary<string, object?>(traits);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _userId = null;
            _traits = new();
        }
    }

    public void AppendTo(Dictionary<string, object?> body)
    {
        lock (_lock)
        {
            if (_userId is null) return;
            body["userId"] = _userId;
            if (_traits.Count > 0) body["userTraits"] = new Dictionary<string, object?>(_traits);
        }
    }
}
