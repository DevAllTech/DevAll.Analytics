using System.Net;
using System.Text.Json;
using Xunit;

namespace DevAll.Analytics.Tests;

public class OfflineQueueTests
{
    private static async Task<string> FillOfflineQueue(int count, Action<DevAllAnalyticsOptions>? configure = null)
    {
        var offline = new CapturingHandler { Offline = true };
        var (sdk, _, dir) = TestSupport.Create(configure, offline);
        for (var i = 0; i < count; i++) await sdk.Send($"e{i}", payload: new { n = i });
        Assert.True(sdk.OfflinePendingCount > 0);
        return dir;
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(20);
    }

    [Fact]
    public async Task Network_failure_saves_the_event_offline()
    {
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, dir) = TestSupport.Create(handler: handler);

        await sdk.Send("offline event", payload: new { key = "value" });

        Assert.Equal(1, sdk.OfflinePendingCount);
        var stored = TestSupport.Parse(File.ReadAllText(Path.Combine(dir, "offline_events.json")));
        Assert.Equal("offline event", stored[0].Str("message"));
        Assert.Equal("value", stored[0].GetProperty("payload").Str("key"));
    }

    [Fact]
    public async Task Server_error_after_all_retries_saves_the_event_offline()
    {
        var handler = new CapturingHandler();
        handler.Responses.Enqueue(HttpStatusCode.InternalServerError);
        handler.Responses.Enqueue(HttpStatusCode.InternalServerError);
        var (sdk, _, _) = TestSupport.Create(o => o.MaxRetries = 1, handler);

        await sdk.Send("server down event");

        Assert.Equal(2, handler.Requests.Count); // 1 attempt + 1 retry
        Assert.Equal(1, sdk.OfflinePendingCount);
    }

    [Fact]
    public async Task Client_error_4xx_is_not_saved_offline()
    {
        var handler = new CapturingHandler();
        handler.Responses.Enqueue(HttpStatusCode.BadRequest);
        var (sdk, _, _) = TestSupport.Create(handler: handler);

        await sdk.Send("bad data");

        Assert.Equal(0, sdk.OfflinePendingCount);
    }

    [Fact]
    public async Task Nothing_is_saved_when_offline_support_is_disabled()
    {
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, dir) = TestSupport.Create(o => o.EnableOffline = false, handler);

        await sdk.Send("lost event");

        Assert.Equal(0, sdk.OfflinePendingCount);
        Assert.False(File.Exists(Path.Combine(dir, "offline_events.json")));
    }

    [Fact]
    public async Task Stored_events_are_sent_when_the_sdk_starts_online()
    {
        var dir = await FillOfflineQueue(2);

        var (sdk, handler, _) = TestSupport.Create(o => o.StorageDirectory = dir);
        await sdk.FlushAsync();

        var request = Assert.Single(handler.Requests);
        Assert.EndsWith("/events/batch", request.Url);
        var events = TestSupport.Events(handler);
        Assert.Equal(new[] { "e0", "e1" }, events.Select(e => e.Str("message")));
        Assert.Equal(1, events[1].GetProperty("payload").GetProperty("n").GetInt32());
        Assert.Equal(0, sdk.OfflinePendingCount);
    }

    [Fact]
    public async Task A_single_stored_event_goes_to_the_single_endpoint()
    {
        var dir = await FillOfflineQueue(1);

        var (sdk, handler, _) = TestSupport.Create(o => o.StorageDirectory = dir);
        await sdk.FlushAsync();

        Assert.EndsWith("/events", Assert.Single(handler.Requests).Url);
        Assert.False(Assert.Single(handler.Requests).Url.EndsWith("/batch"));
    }

    [Fact]
    public async Task Retry_sends_in_chunks_of_25_and_keeps_what_failed()
    {
        var dir = await FillOfflineQueue(30);

        var handler = new CapturingHandler();
        handler.Responses.Enqueue(HttpStatusCode.OK);                  // first chunk (25)
        handler.Responses.Enqueue(HttpStatusCode.InternalServerError); // second chunk (5) fails
        var (sdk, _, _) = TestSupport.Create(o => o.StorageDirectory = dir, handler);
        await sdk.FlushAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(5, sdk.OfflinePendingCount);
        var stored = TestSupport.Parse(File.ReadAllText(Path.Combine(dir, "offline_events.json")));
        Assert.Equal("e25", stored[0].Str("message"));
        Assert.Equal("e29", stored[4].Str("message"));
    }

    [Fact]
    public async Task While_still_offline_the_stored_events_are_kept()
    {
        var dir = await FillOfflineQueue(3);

        var stillOffline = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(o => o.StorageDirectory = dir, stillOffline);
        await sdk.FlushAsync();

        Assert.Equal(3, sdk.OfflinePendingCount);
    }

    [Fact]
    public async Task Events_saved_while_a_retry_runs_are_not_lost()
    {
        var dir = await FillOfflineQueue(2);
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(o => o.StorageDirectory = dir, handler);
        await sdk.FlushAsync();
        Assert.Equal(2, sdk.OfflinePendingCount);

        handler.Offline = false;
        await sdk.RetryOfflineEventsAsync();
        handler.Offline = true;
        await sdk.Send("new offline event");

        Assert.Equal(1, sdk.OfflinePendingCount);
    }

    [Fact]
    public async Task MaxOfflineEvents_drops_the_oldest()
    {
        var dir = await FillOfflineQueue(5, o => o.MaxOfflineEvents = 3);

        var stored = TestSupport.Parse(File.ReadAllText(Path.Combine(dir, "offline_events.json")));
        Assert.Equal(3, stored.GetArrayLength());
        Assert.Equal("e2", stored[0].Str("message"));
        Assert.Equal("e4", stored[2].Str("message"));
    }

    [Fact]
    public async Task ClearOfflineEvents_removes_everything()
    {
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(handler: handler);
        await sdk.Send("a");
        await sdk.Send("b");
        Assert.Equal(2, sdk.OfflinePendingCount);

        sdk.ClearOfflineEvents();

        Assert.Equal(0, sdk.OfflinePendingCount);
    }

    [Fact]
    public void A_corrupted_queue_file_is_cleared()
    {
        var dir = TestSupport.NewStorageDir();
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "offline_events.json");
        File.WriteAllText(file, "{not json");

        var (sdk, _, _) = TestSupport.Create(o =>
        {
            o.StorageDirectory = dir;
            o.EnableOffline = true;
        });

        Assert.Equal(0, sdk.OfflinePendingCount);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task The_queue_survives_a_restart()
    {
        var dir = await FillOfflineQueue(2);

        // A brand-new instance (as after an app restart) sees the persisted events.
        var stillOffline = new CapturingHandler { Offline = true };
        var (restarted, _, _) = TestSupport.Create(o => o.StorageDirectory = dir, stillOffline);

        Assert.Equal(2, restarted.OfflinePendingCount);
    }

    // ─── Connectivity listener ───

    [Fact]
    public async Task Network_coming_back_triggers_the_offline_retry()
    {
        var dir = await FillOfflineQueue(2);
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(o => o.StorageDirectory = dir, handler);
        await sdk.FlushAsync();
        Assert.Equal(2, sdk.OfflinePendingCount);

        handler.Offline = false;
        sdk.HandleNetworkAvailabilityChanged(true);
        await sdk.FlushAsync();

        Assert.Equal(0, sdk.OfflinePendingCount);
    }

    [Fact]
    public async Task Network_going_away_does_not_trigger_a_retry()
    {
        var dir = await FillOfflineQueue(1);
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(o => o.StorageDirectory = dir, handler);
        await sdk.FlushAsync();
        var before = handler.Requests.Count;

        sdk.HandleNetworkAvailabilityChanged(false);
        await sdk.FlushAsync();

        Assert.Equal(before, handler.Requests.Count);
    }

    [Fact]
    public async Task The_periodic_retry_timer_drains_the_queue()
    {
        var dir = await FillOfflineQueue(1);
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(
            o =>
            {
                o.StorageDirectory = dir;
                o.OfflineRetryInterval = TimeSpan.FromMilliseconds(100);
            },
            handler);
        await sdk.FlushAsync();
        Assert.Equal(1, sdk.OfflinePendingCount);

        handler.Offline = false;
        await WaitUntil(() => sdk.OfflinePendingCount == 0);

        Assert.Equal(0, sdk.OfflinePendingCount);
    }

    [Fact]
    public void The_real_network_listener_can_be_enabled_and_disposed()
    {
        var (sdk, _, _) = TestSupport.Create(o => o.RetryOnNetworkChange = true);

        sdk.Dispose();
    }
}

public class CompressionTests
{
    [Fact]
    public async Task Gzip_sets_content_encoding_and_a_valid_gzip_body()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.EnableCompression = true);

        await sdk.Send("compressed event", payload: new { a = 1 });

        var request = Assert.Single(handler.Requests);
        Assert.Equal("gzip", request.ContentEncoding);
        Assert.Equal(0x1f, request.RawBody![0]);
        Assert.Equal(0x8b, request.RawBody[1]);
        Assert.Equal("application/json", request.ContentType);

        // The handler already decompressed it: it must be the same JSON as the plain request.
        Assert.Equal("compressed event", TestSupport.Parse(request.Body).Str("message"));
        Assert.Equal("x-project-token", request.Headers.Keys.Single(k => k == "x-project-token"));
    }

    [Fact]
    public async Task Without_compression_there_is_no_content_encoding()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.Send();

        var request = Assert.Single(handler.Requests);
        Assert.Null(request.ContentEncoding);
        Assert.Equal((byte)'{', request.RawBody![0]);
    }

    [Fact]
    public async Task Compressed_batches_use_the_batch_endpoint()
    {
        var (sdk, handler, _) = TestSupport.Create(o =>
        {
            o.EnableCompression = true;
            o.EnableBatch = true;
            o.BatchSize = 2;
        });

        await sdk.Send("one");
        await sdk.Send("two");

        var request = Assert.Single(handler.Requests);
        Assert.EndsWith("/events/batch", request.Url);
        Assert.Equal("gzip", request.ContentEncoding);
        Assert.Equal(2, TestSupport.Parse(request.Body).GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task Stored_events_are_also_compressed_when_retried()
    {
        var offline = new CapturingHandler { Offline = true };
        var (first, _, dir) = TestSupport.Create(o => o.EnableCompression = true, offline);
        await first.Send("stored");

        var (second, handler, _) = TestSupport.Create(o =>
        {
            o.EnableCompression = true;
            o.StorageDirectory = dir;
        });
        await second.FlushAsync();

        Assert.Equal("gzip", Assert.Single(handler.Requests).ContentEncoding);
    }
}
