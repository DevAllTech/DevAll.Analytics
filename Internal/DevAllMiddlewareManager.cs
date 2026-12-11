using System.Text.Json;

namespace DevAll.Analytics;

/// <summary>
/// Event middleware (<c>OnBeforeSend</c>): receives the event map before it is sent and can
/// return it modified, return it as is, or return <c>null</c> to block the event.
/// </summary>
public delegate Dictionary<string, object?>? DevAllEventMiddleware(Dictionary<string, object?> @event);

/// <summary>Ordered chain of <see cref="DevAllEventMiddleware"/>; any <c>null</c> blocks the event.</summary>
internal sealed class DevAllMiddlewareManager
{
    private readonly object _lock = new();
    private List<DevAllEventMiddleware> _middlewares = new();

    public int Count
    {
        get { lock (_lock) return _middlewares.Count; }
    }

    public void Add(DevAllEventMiddleware middleware)
    {
        lock (_lock) _middlewares = new List<DevAllEventMiddleware>(_middlewares) { middleware };
    }

    public void Remove(DevAllEventMiddleware middleware)
    {
        lock (_lock)
        {
            var copy = new List<DevAllEventMiddleware>(_middlewares);
            copy.Remove(middleware);
            _middlewares = copy;
        }
    }

    public void Clear()
    {
        lock (_lock) _middlewares = new List<DevAllEventMiddleware>();
    }

    /// <summary>
    /// Runs the event through every middleware. Returns the (possibly modified) event or
    /// <c>null</c> when blocked. A middleware that throws also blocks the event: failing
    /// closed avoids leaking data a redaction middleware was supposed to remove.
    /// </summary>
    public Dictionary<string, object?>? Process(Dictionary<string, object?> @event, Action<string> log)
    {
        List<DevAllEventMiddleware> chain;
        lock (_lock) chain = _middlewares;

        Dictionary<string, object?>? current = new(@event);
        foreach (var middleware in chain)
        {
            try
            {
                current = middleware(current!);
            }
            catch (Exception ex)
            {
                log($"Middleware threw ({ex.GetType().Name}: {ex.Message}); event blocked.");
                return null;
            }

            if (current is null)
            {
                log("Event blocked by middleware.");
                return null;
            }
        }

        return current;
    }

    /// <summary>
    /// Converts a payload/deviceInfo object (e.g. an anonymous type) into an editable map so
    /// middleware can add/remove top-level keys, like the Map the Flutter SDK hands over.
    /// Nested values of non-map objects become <see cref="JsonElement"/>.
    /// </summary>
    public static object? ToEditable(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case Dictionary<string, object?> dict:
                return new Dictionary<string, object?>(dict);
            case IDictionary<string, object?> idict:
                return new Dictionary<string, object?>(idict);
        }

        try
        {
            var element = JsonSerializer.SerializeToElement(value);
            if (element.ValueKind != JsonValueKind.Object) return value;

            var map = new Dictionary<string, object?>();
            foreach (var property in element.EnumerateObject())
                map[property.Name] = property.Value;
            return map;
        }
        catch
        {
            return value;
        }
    }
}
