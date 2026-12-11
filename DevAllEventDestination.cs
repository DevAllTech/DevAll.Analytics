namespace DevAll.Analytics;

/// <summary>
/// Adapter for forwarding every tracked event to another service (Sentry, Firebase, Mixpanel, ...).
/// Register with <see cref="DevAllAnalytics.AddDestination"/> or <see cref="DevAllAnalyticsOptions.Destinations"/>.
/// </summary>
/// <example>
/// <code>
/// class SentryDestination : IDevAllEventDestination
/// {
///     public string Name =&gt; "Sentry";
///     public Task SendEventAsync(IReadOnlyDictionary&lt;string, object?&gt; @event) { /* forward */ return Task.CompletedTask; }
/// }
/// analytics.AddDestination(new SentryDestination());
/// </code>
/// </example>
public interface IDevAllEventDestination
{
    /// <summary>Name of this destination (used in debug logs).</summary>
    string Name { get; }

    /// <summary>Receives a copy of the event exactly as it is sent to DevAll (after middleware).</summary>
    Task SendEventAsync(IReadOnlyDictionary<string, object?> @event);
}

/// <summary>Fan-out to the registered destinations; a failing destination never blocks the others.</summary>
internal sealed class DevAllDestinationManager
{
    private readonly object _lock = new();
    private List<IDevAllEventDestination> _destinations = new();

    public int Count
    {
        get { lock (_lock) return _destinations.Count; }
    }

    public IReadOnlyList<string> Names
    {
        get { lock (_lock) return _destinations.Select(d => d.Name).ToList(); }
    }

    public void Add(IDevAllEventDestination destination)
    {
        lock (_lock) _destinations = new List<IDevAllEventDestination>(_destinations) { destination };
    }

    public void Remove(IDevAllEventDestination destination)
    {
        lock (_lock)
        {
            var copy = new List<IDevAllEventDestination>(_destinations);
            copy.Remove(destination);
            _destinations = copy;
        }
    }

    public void Clear()
    {
        lock (_lock) _destinations = new List<IDevAllEventDestination>();
    }

    public async Task ForwardAsync(Dictionary<string, object?> @event, Action<string> log)
    {
        List<IDevAllEventDestination> snapshot;
        lock (_lock) snapshot = _destinations;
        if (snapshot.Count == 0) return;

        foreach (var destination in snapshot)
        {
            try
            {
                await destination.SendEventAsync(new Dictionary<string, object?>(@event)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log($"Destination \"{destination.Name}\" failed: {ex.Message}");
            }
        }
    }
}
