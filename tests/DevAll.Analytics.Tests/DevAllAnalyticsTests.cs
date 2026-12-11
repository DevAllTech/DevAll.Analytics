using System.Diagnostics;
using System.Net;
using Xunit;

namespace DevAll.Analytics.Tests;

public class DevAllAnalyticsTests
{
    private static (DevAllAnalytics Sdk, CapturingHandler Handler) CreateSdk(
        DevAllAnalyticsOptions? options = null,
        params HttpStatusCode[] responses)
    {
        var handler = new CapturingHandler();
        foreach (var r in responses) handler.Responses.Enqueue(r);

        options ??= new DevAllAnalyticsOptions();
        options.HttpClient = new HttpClient(handler);
        options.StorageDirectory ??= TestSupport.NewStorageDir();

        return (new DevAllAnalytics("tok-123", options), handler);
    }

    [Fact]
    public async Task Single_event_posts_to_events_endpoint_with_expected_shape()
    {
        var (sdk, handler) = CreateSdk(new DevAllAnalyticsOptions
        {
            BaseUrl = "https://example.test/api/v1",
        });

        await sdk.TrackEventAsync(
            DevAllEventType.Error, DevAllEnvironment.Prod, "cat", "hello", new { a = 1 });

        var req = Assert.Single(handler.Requests);
        Assert.Equal("https://example.test/api/v1/events", req.Url);
        Assert.Contains("\"deviceId\"", req.Body);
        Assert.Contains("\"type\":\"error\"", req.Body);
        Assert.Contains("\"environment\":\"prod\"", req.Body);
        Assert.Equal("tok-123", req.Headers["x-project-token"]);
    }

    [Fact]
    public async Task Content_type_has_no_charset_parameter()
    {
        var (sdk, handler) = CreateSdk();

        await sdk.TrackEventAsync(
            DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { });

        // Must be exactly "application/json" - NOT "application/json; charset=utf-8".
        Assert.Equal("application/json", handler.Requests[0].ContentType);
    }

    [Fact]
    public async Task Message_is_truncated_to_500_chars()
    {
        var (sdk, handler) = CreateSdk();

        await sdk.TrackEventAsync(
            DevAllEventType.Info, DevAllEnvironment.Dev, "c", new string('x', 800), new { });

        Assert.Contains(new string('x', 500), handler.Requests[0].Body);
        Assert.DoesNotContain(new string('x', 501), handler.Requests[0].Body);
    }

    [Fact]
    public async Task Ip_is_omitted_when_null_and_included_when_provided()
    {
        var (sdk1, h1) = CreateSdk();
        await sdk1.TrackEventAsync(DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { });
        Assert.DoesNotContain("\"ip\"", h1.Requests[0].Body);

        var (sdk2, h2) = CreateSdk();
        await sdk2.TrackEventAsync(DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { }, ip: "1.2.3.4");
        Assert.Contains("\"ip\":\"1.2.3.4\"", h2.Requests[0].Body);
    }

    [Fact]
    public async Task Default_device_info_is_serialized_as_camelCase()
    {
        var (sdk, handler) = CreateSdk();

        await sdk.TrackEventAsync(DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { });

        var body = handler.Requests[0].Body;
        Assert.Contains("\"platform\"", body);
        Assert.Contains("\"isPhysicalDevice\"", body);
        // Must not leak PascalCase property names.
        Assert.DoesNotContain("\"Platform\"", body);
        Assert.DoesNotContain("\"IsPhysicalDevice\"", body);
    }

    [Fact]
    public async Task Batch_queues_until_size_then_flushes_to_batch_endpoint()
    {
        var (sdk, handler) = CreateSdk(new DevAllAnalyticsOptions
        {
            EnableBatch = true,
            BatchSize = 3,
            FlushInterval = TimeSpan.Zero, // disable timer, test size trigger only
        });

        await sdk.TrackEventAsync(DevAllEventType.Log, DevAllEnvironment.Dev, "c", "m1", new { });
        await sdk.TrackEventAsync(DevAllEventType.Log, DevAllEnvironment.Dev, "c", "m2", new { });
        Assert.Equal(2, sdk.QueueLength);
        Assert.Empty(handler.Requests);

        await sdk.TrackEventAsync(DevAllEventType.Log, DevAllEnvironment.Dev, "c", "m3", new { });

        var req = Assert.Single(handler.Requests);
        Assert.EndsWith("/events/batch", req.Url);
        Assert.Contains("\"events\":[", req.Body);
        Assert.Equal(0, sdk.QueueLength);
    }

    [Fact]
    public async Task Flush_sends_pending_queued_events()
    {
        var (sdk, handler) = CreateSdk(new DevAllAnalyticsOptions
        {
            EnableBatch = true,
            BatchSize = 100,
            FlushInterval = TimeSpan.Zero,
        });

        await sdk.TrackEventAsync(DevAllEventType.Log, DevAllEnvironment.Dev, "c", "m1", new { });
        Assert.Empty(handler.Requests);

        await sdk.FlushAsync();

        Assert.Single(handler.Requests);
        Assert.Equal(0, sdk.QueueLength);
    }

    [Fact]
    public async Task Retries_on_500_then_succeeds()
    {
        var (sdk, handler) = CreateSdk(
            new DevAllAnalyticsOptions { MaxRetries = 3 },
            HttpStatusCode.InternalServerError, HttpStatusCode.OK);

        var sw = Stopwatch.StartNew();
        await sdk.TrackEventAsync(DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { });
        sw.Stop();

        Assert.Equal(2, handler.Requests.Count);
        Assert.True(sw.ElapsedMilliseconds >= 900, $"expected >=900ms backoff, got {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task Does_not_retry_on_4xx()
    {
        var (sdk, handler) = CreateSdk(
            new DevAllAnalyticsOptions { MaxRetries = 3 },
            HttpStatusCode.BadRequest);

        await sdk.TrackEventAsync(DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { });

        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Empty_token_throws()
    {
        Assert.Throws<ArgumentException>(() => new DevAllAnalytics("  "));
    }

    [Fact]
    public async Task Injected_http_client_is_not_disposed_by_sdk()
    {
        var handler = new CapturingHandler();
        var client = new HttpClient(handler);
        var sdk = new DevAllAnalytics("tok", new DevAllAnalyticsOptions
        {
            HttpClient = client,
            StorageDirectory = TestSupport.NewStorageDir(),
        });

        await sdk.DisposeAsync();

        // The injected client is owned by the caller, so it must remain usable
        // after the SDK is disposed (a disposed client would throw here).
        var response = await client.GetAsync("https://example.test/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
