using System.Text.Json;
using Xunit;

namespace DevAll.Analytics.Tests;

/// <summary>
/// Wire-format parity with the Flutter SDK: same JSON keys and value formats, so the backend
/// and dashboard treat every SDK identically.
/// </summary>
public class ParityPayloadTests
{
    [Fact]
    public async Task Plain_event_keeps_the_legacy_shape_and_adds_no_extra_fields()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.Send("hello");

        var evt = TestSupport.Events(handler).Single();
        var keys = evt.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(
            new[] { "category", "deviceId", "deviceInfo", "environment", "message", "payload", "timestamp", "type" },
            keys);
    }

    [Fact]
    public async Task Full_event_has_the_same_keys_as_flutter()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.Identify("user-1", email: "a@b.c", name: "Ana");
        sdk.StartSession();
        sdk.TrackScreen("Home");

        await sdk.TrackEventAsync(
            DevAllEventType.Error, DevAllEnvironment.Prod, "auth", "Login failed",
            new { code = 401 }, new { platform = "test" },
            new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc), "127.0.0.1");

        var evt = TestSupport.Events(handler).Single();
        var keys = evt.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(
            new[]
            {
                "breadcrumbs", "category", "deviceId", "deviceInfo", "environment", "ip", "message",
                "payload", "screen", "sessionId", "sessionStart", "timestamp", "type", "userId", "userTraits",
            },
            keys);

        Assert.Equal("error", evt.Str("type"));
        Assert.Equal("prod", evt.Str("environment"));
        Assert.Equal("2025-01-01T12:00:00.000Z", evt.Str("timestamp"));
        Assert.Equal(401, evt.GetProperty("payload").GetProperty("code").GetInt32());
        Assert.Equal("Home", evt.Str("screen"));
    }

    [Fact]
    public async Task Timestamps_use_millisecond_utc_iso_format()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.Clock = () => new DateTime(2025, 3, 4, 5, 6, 7, 89, DateTimeKind.Utc);
        sdk.StartSession();

        await sdk.Send();

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal("2025-03-04T05:06:07.089Z", evt.Str("timestamp"));
        Assert.Equal("2025-03-04T05:06:07.089Z", evt.Str("sessionStart"));
    }

    [Fact]
    public async Task Default_device_info_reports_a_normalized_platform_name()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.TrackEventAsync(DevAllEventType.Info, DevAllEnvironment.Dev, "c", "m", new { });

        var platform = TestSupport.Events(handler).Single().GetProperty("deviceInfo").Str("platform");
        Assert.Contains(platform, new[] { "windows", "linux", "macos", "android", "ios", "unknown" });
    }

    [Fact]
    public async Task Default_timestamp_is_parseable()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.Send();

        var ts = TestSupport.Events(handler).Single().Str("timestamp");
        Assert.True(DateTime.TryParse(ts, out _));
        Assert.EndsWith("Z", ts);
    }

    [Fact]
    public async Task Batch_size_is_capped_at_the_api_limit()
    {
        // The API rejects /events/batch with more than 100 events.
        var (sdk, handler, _) = TestSupport.Create(o => { o.EnableBatch = true; o.BatchSize = 5000; });

        for (var i = 0; i < 100; i++) await sdk.Send($"e{i}");

        var request = Assert.Single(handler.Requests);
        Assert.Equal(100, TestSupport.Parse(request.Body).GetProperty("events").GetArrayLength());
    }

    [Fact]
    public void Whitespace_token_throws()
    {
        Assert.Throws<ArgumentException>(() => new DevAllAnalytics("   "));
    }
}
