namespace DevAll.Analytics;

/// <summary>
/// Tracks the current screen and how long it stayed open. Starting a screen automatically ends the
/// previous one and reports its duration through <see cref="OnScreenEnd"/>.
/// </summary>
internal sealed class DevAllScreenTracker
{
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private string? _currentScreen;
    private DateTime? _screenStart;

    public DevAllScreenTracker(Func<DateTime> now) => _now = now;

    public Action<string, TimeSpan>? OnScreenEnd { get; set; }

    public string? CurrentScreen
    {
        get { lock (_lock) return _currentScreen; }
    }

    public void TrackScreen(string screenName)
    {
        EndCurrent();
        lock (_lock)
        {
            _currentScreen = screenName;
            _screenStart = _now();
        }
    }

    public void EndScreen()
    {
        EndCurrent();
        lock (_lock)
        {
            _currentScreen = null;
            _screenStart = null;
        }
    }

    public void AppendTo(Dictionary<string, object?> body)
    {
        lock (_lock)
        {
            if (_currentScreen is not null) body["screen"] = _currentScreen;
        }
    }

    // The callback runs while the previous screen is still "current", so the "screen ended"
    // event carries that screen's name, exactly like the Flutter SDK.
    private void EndCurrent()
    {
        string? name;
        DateTime? start;
        lock (_lock)
        {
            name = _currentScreen;
            start = _screenStart;
        }

        if (name is not null && start is { } began)
            OnScreenEnd?.Invoke(name, _now() - began);
    }
}
