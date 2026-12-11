using System.Text.Json;

namespace DevAll.Analytics.Tests;

/// <summary>Shared helpers: isolated storage directories, SDK factory and JSON parsing.</summary>
internal static class TestSupport
{
    public static string NewStorageDir() =>
        Path.Combine(Path.GetTempPath(), "devall-analytics-tests", Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Creates an SDK wired to a <see cref="CapturingHandler"/> and a private storage directory.
    /// Retries are off by default so failure tests do not wait for the backoff.
    /// </summary>
    public static (DevAllAnalytics Sdk, CapturingHandler Handler, string Dir) Create(
        Action<DevAllAnalyticsOptions>? configure = null,
        CapturingHandler? handler = null)
    {
        handler ??= new CapturingHandler();
        var options = new DevAllAnalyticsOptions
        {
            HttpClient = new HttpClient(handler),
            StorageDirectory = NewStorageDir(),
            MaxRetries = 0,
            FlushInterval = TimeSpan.Zero,
            RetryOnNetworkChange = false,
        };
        configure?.Invoke(options);
        return (new DevAllAnalytics("test-token", options), handler, options.StorageDirectory!);
    }

    public static Task Track(
        this DevAllAnalytics sdk,
        string message = "m",
        string category = "test",
        object? payload = null,
        DevAllEventType type = DevAllEventType.Info) =>
        sdk.TrackEventAsync(
            type,
            DevAllEnvironment.Dev,
            category,
            message,
            payload ?? new { },
            deviceInfo: new { platform = "test" });

    public static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>Every event sent so far (single or batch bodies flattened), in order.</summary>
    public static List<JsonElement> Events(CapturingHandler handler)
    {
        var events = new List<JsonElement>();
        foreach (var request in handler.Requests)
        {
            var root = Parse(request.Body);
            if (root.TryGetProperty("events", out var batch))
                events.AddRange(batch.EnumerateArray().Select(e => e.Clone()));
            else
                events.Add(root);
        }

        return events;
    }

    public static string Str(this JsonElement element, string name) => element.GetProperty(name).GetString()!;

    public static bool Has(this JsonElement element, string name) => element.TryGetProperty(name, out _);
}
