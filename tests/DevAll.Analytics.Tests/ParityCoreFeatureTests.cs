using Xunit;

namespace DevAll.Analytics.Tests;

// Mirrors the Flutter test groups: user identity, session tracking, breadcrumbs, sampling,
// rate limiting, middleware, consent, screen tracking, multi-destination and debug log.

public class UserIdentityTests
{
    [Fact]
    public async Task Identify_adds_userId_and_traits_to_events()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.Identify("user-123", email: "test@example.com", name: "Test User");
        await sdk.Send("identified event");

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal("user-123", evt.Str("userId"));
        var traits = evt.GetProperty("userTraits");
        Assert.Equal("test@example.com", traits.Str("email"));
        Assert.Equal("Test User", traits.Str("name"));
    }

    [Fact]
    public async Task Extra_traits_are_merged_into_userTraits()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.Identify("u", email: "a@b.c", traits: new Dictionary<string, object?> { ["plan"] = "pro" });
        await sdk.Send();

        var traits = TestSupport.Events(handler).Single().GetProperty("userTraits");
        Assert.Equal("pro", traits.Str("plan"));
        Assert.Equal("a@b.c", traits.Str("email"));
    }

    [Fact]
    public async Task Identify_without_traits_omits_userTraits()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.Identify("u1");
        await sdk.Send();

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal("u1", evt.Str("userId"));
        Assert.False(evt.Has("userTraits"));
    }

    [Fact]
    public async Task ClearIdentity_removes_userId_from_events()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.Identify("user-123", email: "x@y.z");
        sdk.ClearIdentity();
        await sdk.Send("anonymous event");

        var evt = TestSupport.Events(handler).Single();
        Assert.False(evt.Has("userId"));
        Assert.False(evt.Has("userTraits"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Identify_throws_on_empty_userId(string userId)
    {
        var (sdk, _, _) = TestSupport.Create();
        Assert.Throws<ArgumentException>(() => sdk.Identify(userId));
    }

    [Fact]
    public void CurrentUserId_returns_the_identified_user()
    {
        var (sdk, _, _) = TestSupport.Create();

        sdk.Identify("u1");
        Assert.Equal("u1", sdk.CurrentUserId);

        sdk.ClearIdentity();
        Assert.Null(sdk.CurrentUserId);
    }
}

public class SessionTests
{
    [Fact]
    public void StartSession_generates_a_uuid_session_id()
    {
        var (sdk, _, _) = TestSupport.Create();

        var id = sdk.StartSession();

        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal(id, sdk.CurrentSessionId);
    }

    [Fact]
    public async Task SessionId_and_sessionStart_are_included_in_events()
    {
        var (sdk, handler, _) = TestSupport.Create();

        var id = sdk.StartSession();
        await sdk.Send("session event");

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal(id, evt.Str("sessionId"));
        Assert.True(evt.Has("sessionStart"));
    }

    [Fact]
    public async Task EndSession_clears_the_session()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.StartSession();
        sdk.EndSession();
        await sdk.Send();

        Assert.Null(sdk.CurrentSessionId);
        Assert.False(TestSupport.Events(handler).Single().Has("sessionId"));
    }

    [Fact]
    public async Task Without_a_session_events_have_no_sessionId()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.Send();

        Assert.False(TestSupport.Events(handler).Single().Has("sessionId"));
    }

    [Fact]
    public async Task Session_timeout_starts_a_new_session_after_inactivity()
    {
        var now = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var (sdk, handler, _) = TestSupport.Create(o => o.SessionTimeout = TimeSpan.FromMinutes(30));
        sdk.Clock = () => now;

        var first = sdk.StartSession();
        await sdk.Send("a");

        now = now.AddMinutes(10);
        await sdk.Send("b"); // still inside the window

        now = now.AddMinutes(31);
        await sdk.Send("c"); // inactive for 31 min -> new session

        var events = TestSupport.Events(handler);
        Assert.Equal(first, events[0].Str("sessionId"));
        Assert.Equal(first, events[1].Str("sessionId"));
        Assert.NotEqual(first, events[2].Str("sessionId"));
    }

    [Fact]
    public async Task Sessions_never_expire_by_default()
    {
        var now = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var (sdk, handler, _) = TestSupport.Create();
        sdk.Clock = () => now;

        var id = sdk.StartSession();
        await sdk.Send("a");
        now = now.AddDays(3);
        await sdk.Send("b");

        Assert.All(TestSupport.Events(handler), e => Assert.Equal(id, e.Str("sessionId")));
    }
}

public class BreadcrumbTests
{
    [Fact]
    public void AddBreadcrumb_stores_breadcrumbs()
    {
        var (sdk, _, _) = TestSupport.Create();

        sdk.AddBreadcrumb("ui", "Button clicked", new { button = "submit" });

        var crumb = Assert.Single(sdk.Breadcrumbs);
        Assert.Equal("ui", crumb.Category);
        Assert.Equal("Button clicked", crumb.Message);
        Assert.NotNull(crumb.Data);
    }

    [Fact]
    public async Task Breadcrumbs_are_sent_with_error_events_only()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.AddBreadcrumb("navigation", "Opened settings");
        sdk.AddBreadcrumb("ui", "Clicked save", new { button = "save" });
        await sdk.Send("info event");
        await sdk.Send("Null pointer exception", "crash", type: DevAllEventType.Error);

        var events = TestSupport.Events(handler);
        Assert.False(events[0].Has("breadcrumbs"));

        var crumbs = events[1].GetProperty("breadcrumbs");
        // 2 manual breadcrumbs + the previous info event; the error itself is added afterwards.
        Assert.Equal(3, crumbs.GetArrayLength());
        Assert.Equal("navigation", crumbs[0].Str("category"));
        Assert.Equal("Opened settings", crumbs[0].Str("message"));
        Assert.True(crumbs[0].Has("timestamp"));
        Assert.False(crumbs[0].Has("data"));
        Assert.Equal("save", crumbs[1].GetProperty("data").Str("button"));
    }

    [Fact]
    public void Breadcrumbs_respect_the_max_limit_dropping_the_oldest()
    {
        var (sdk, _, _) = TestSupport.Create(o => o.MaxBreadcrumbs = 3);

        for (var i = 0; i < 5; i++) sdk.AddBreadcrumb("test", $"crumb {i}");

        Assert.Equal(3, sdk.Breadcrumbs.Count);
        Assert.Equal("crumb 2", sdk.Breadcrumbs[0].Message);
        Assert.Equal("crumb 4", sdk.Breadcrumbs[2].Message);
    }

    [Fact]
    public void Default_limit_is_50()
    {
        var (sdk, _, _) = TestSupport.Create();

        for (var i = 0; i < 60; i++) sdk.AddBreadcrumb("test", $"crumb {i}");

        Assert.Equal(50, sdk.Breadcrumbs.Count);
        Assert.Equal("crumb 10", sdk.Breadcrumbs[0].Message);
    }

    [Fact]
    public async Task Tracked_events_become_breadcrumbs()
    {
        var (sdk, _, _) = TestSupport.Create();

        await sdk.Send("did something", "action");

        var crumb = Assert.Single(sdk.Breadcrumbs);
        Assert.Equal("action", crumb.Category);
        Assert.Equal("did something", crumb.Message);
    }

    [Fact]
    public void ClearBreadcrumbs_removes_everything()
    {
        var (sdk, _, _) = TestSupport.Create();

        sdk.AddBreadcrumb("test", "crumb");
        sdk.ClearBreadcrumbs();

        Assert.Empty(sdk.Breadcrumbs);
    }
}

public class SamplingTests
{
    [Fact]
    public async Task SamplingRate_zero_blocks_all_events()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.SamplingRate = 0.0);

        for (var i = 0; i < 10; i++) await sdk.Send($"sampled {i}");

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SamplingRate_one_sends_everything()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.SamplingRate = 1.0);

        for (var i = 0; i < 5; i++) await sdk.Send($"e{i}");

        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task Fractional_rate_drops_events_whose_draw_is_above_the_rate()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.SamplingRate = 0.5);

        sdk.RandomSource = () => 0.7;
        await sdk.Send("dropped");
        sdk.RandomSource = () => 0.3;
        await sdk.Send("kept");

        Assert.Equal("kept", TestSupport.Events(handler).Single().Str("message"));
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(double.PositiveInfinity)]
    public async Task Rates_above_one_are_clamped_to_one(double rate)
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.SamplingRate = rate);
        sdk.RandomSource = () => 0.999;

        await sdk.Send();

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Negative_rates_are_clamped_to_zero()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.SamplingRate = -1);

        await sdk.Send();

        Assert.Empty(handler.Requests);
    }
}

public class RateLimitTests
{
    [Fact]
    public async Task Events_over_the_limit_are_dropped()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.MaxEventsPerMinute = 3);

        for (var i = 0; i < 5; i++) await sdk.Send($"limited {i}");

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Rate_limiter_is_disabled_by_default()
    {
        var (sdk, handler, _) = TestSupport.Create();

        for (var i = 0; i < 10; i++) await sdk.Send($"e{i}");

        Assert.Equal(10, handler.Requests.Count);
    }

    [Fact]
    public async Task The_window_slides_after_one_minute()
    {
        var now = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var (sdk, handler, _) = TestSupport.Create(o => o.MaxEventsPerMinute = 2);
        sdk.Clock = () => now;

        await sdk.Send("1");
        await sdk.Send("2");
        await sdk.Send("3"); // dropped

        now = now.AddSeconds(61);
        await sdk.Send("4"); // window slid, allowed again

        Assert.Equal(new[] { "1", "2", "4" }, TestSupport.Events(handler).Select(e => e.Str("message")));
    }
}

public class MiddlewareTests
{
    [Fact]
    public async Task Middleware_can_modify_events()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.AddMiddleware(e =>
        {
            e["custom_field"] = "injected";
            return e;
        });

        await sdk.Send("middleware test");

        Assert.Equal("injected", TestSupport.Events(handler).Single().Str("custom_field"));
    }

    [Fact]
    public async Task Middleware_can_block_events_by_returning_null()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.AddMiddleware(e => (string?)e["category"] == "blocked" ? null : e);

        await sdk.Send("should be blocked", "blocked");
        await sdk.Send("should be sent", "allowed");

        Assert.Equal("allowed", TestSupport.Events(handler).Single().Str("category"));
    }

    [Fact]
    public async Task Middleware_can_redact_sensitive_payload_fields()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.AddMiddleware(e =>
        {
            if (e["payload"] is Dictionary<string, object?> payload)
            {
                payload.Remove("password");
                payload.Remove("creditCard");
            }

            return e;
        });

        await sdk.Send(
            "login attempt",
            "auth",
            new { email = "user@test.com", password = "secret123", creditCard = "4111-1111-1111-1111" });

        var payload = TestSupport.Events(handler).Single().GetProperty("payload");
        Assert.Equal("user@test.com", payload.Str("email"));
        Assert.False(payload.Has("password"));
        Assert.False(payload.Has("creditCard"));
    }

    [Fact]
    public async Task OnBeforeSend_option_registers_a_hook()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.OnBeforeSend = e =>
        {
            e["tag"] = "from-options";
            return e;
        });

        await sdk.Send();

        Assert.Equal("from-options", TestSupport.Events(handler).Single().Str("tag"));
    }

    [Fact]
    public async Task Hooks_run_in_order_and_a_null_stops_the_chain()
    {
        var (sdk, handler, _) = TestSupport.Create();
        var order = new List<string>();
        sdk.AddMiddleware(e => { order.Add("first"); return e; });
        sdk.AddMiddleware(e => { order.Add("second"); return null; });
        sdk.AddMiddleware(e => { order.Add("third"); return e; });

        await sdk.Send();

        Assert.Equal(new[] { "first", "second" }, order);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_throwing_hook_blocks_the_event_instead_of_leaking_it()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.AddMiddleware(_ => throw new InvalidOperationException("boom"));

        await sdk.Send("secret");

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task RemoveMiddleware_and_ClearMiddleware_stop_the_hooks()
    {
        var (sdk, handler, _) = TestSupport.Create();
        DevAllEventMiddleware blockAll = _ => null;
        sdk.AddMiddleware(blockAll);
        sdk.AddMiddleware(blockAll);

        await sdk.Send("blocked");
        sdk.RemoveMiddleware(blockAll); // removes one occurrence, the other still blocks
        await sdk.Send("still blocked");
        sdk.ClearMiddleware();
        await sdk.Send("sent");

        Assert.Equal("sent", TestSupport.Events(handler).Single().Str("message"));
    }

    [Fact]
    public async Task Middleware_does_not_mutate_the_callers_dictionary_payload()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.AddMiddleware(e =>
        {
            ((Dictionary<string, object?>)e["payload"]!).Remove("secret");
            return e;
        });
        var original = new Dictionary<string, object?> { ["secret"] = "x", ["keep"] = 1 };

        await sdk.Send("m", payload: original);

        Assert.True(original.ContainsKey("secret"));
        Assert.False(TestSupport.Events(handler).Single().GetProperty("payload").Has("secret"));
    }
}

public class ConsentTests
{
    [Fact]
    public async Task Events_are_blocked_when_consent_is_revoked()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.SetConsent(false);
        await sdk.Send("should be blocked");

        Assert.Empty(handler.Requests);
        Assert.False(sdk.IsTrackingAllowed);
    }

    [Fact]
    public async Task Events_are_sent_when_consent_is_granted()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.SetConsent(true);
        await sdk.Send("should be sent");

        Assert.Single(handler.Requests);
        Assert.True(sdk.IsConsentGranted());
    }

    [Fact]
    public async Task Consent_defaults_to_allowed_opt_out_model()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.Send("default consent");

        Assert.Single(handler.Requests);
        Assert.Null(sdk.IsConsentGranted());
        Assert.True(sdk.IsTrackingAllowed);
    }

    [Fact]
    public async Task Consent_is_persisted_across_instances()
    {
        var (first, _, dir) = TestSupport.Create();
        first.SetConsent(false);

        var (second, handler, _) = TestSupport.Create(o => o.StorageDirectory = dir);
        await second.Send("after restart");

        Assert.False(second.IsConsentGranted());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Consent_can_be_granted_again()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.SetConsent(false);
        sdk.SetConsent(true);
        await sdk.Send();

        Assert.Single(handler.Requests);
    }
}

public class ScreenTrackingTests
{
    [Fact]
    public async Task TrackScreen_adds_the_screen_to_events_and_a_navigation_breadcrumb()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.TrackScreen("HomePage");
        await sdk.Send("event on home");

        Assert.Equal("HomePage", TestSupport.Events(handler).Single().Str("screen"));
        Assert.Contains(sdk.Breadcrumbs, b => b.Category == "navigation" && b.Message == "Screen: HomePage");
    }

    [Fact]
    public void CurrentScreen_tracks_the_active_screen()
    {
        var (sdk, _, _) = TestSupport.Create();

        sdk.TrackScreen("ProfilePage");
        Assert.Equal("ProfilePage", sdk.CurrentScreen);

        sdk.EndScreen();
        Assert.Null(sdk.CurrentScreen);
    }

    [Fact]
    public async Task Changing_screen_sends_a_duration_metric_for_the_previous_one()
    {
        var now = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var (sdk, handler, _) = TestSupport.Create();
        sdk.Clock = () => now;

        sdk.TrackScreen("Home");
        now = now.AddMilliseconds(1500);
        sdk.TrackScreen("Profile");
        await sdk.FlushAsync();

        var metric = TestSupport.Events(handler).Single();
        Assert.Equal("metric", metric.Str("type"));
        Assert.Equal("prod", metric.Str("environment"));
        Assert.Equal("screen_view", metric.Str("category"));
        Assert.Equal("Screen ended: Home", metric.Str("message"));
        Assert.Equal("Home", metric.GetProperty("payload").Str("screen"));
        Assert.Equal(1500, metric.GetProperty("payload").GetProperty("durationMs").GetInt64());
        Assert.Equal("Home", metric.Str("screen")); // still the previous screen, like Flutter
        Assert.Equal("Profile", sdk.CurrentScreen);
    }

    [Fact]
    public async Task EndScreen_sends_the_duration_and_clears_the_screen()
    {
        var now = new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var (sdk, handler, _) = TestSupport.Create();
        sdk.Clock = () => now;

        sdk.TrackScreen("Settings");
        now = now.AddSeconds(4);
        sdk.EndScreen();
        await sdk.FlushAsync();

        var metric = TestSupport.Events(handler).Single();
        Assert.Equal(4000, metric.GetProperty("payload").GetProperty("durationMs").GetInt64());
        Assert.Null(sdk.CurrentScreen);
    }

    [Fact]
    public async Task First_screen_does_not_send_a_metric()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.TrackScreen("Home");
        await sdk.FlushAsync();

        Assert.Empty(handler.Requests);
    }
}

public class DestinationTests
{
    private sealed class Recording : IDevAllEventDestination
    {
        public List<IReadOnlyDictionary<string, object?>> Events { get; } = new();
        public string Name => "Test";

        public Task SendEventAsync(IReadOnlyDictionary<string, object?> @event)
        {
            Events.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class Failing : IDevAllEventDestination
    {
        public string Name => "Failing";
        public Task SendEventAsync(IReadOnlyDictionary<string, object?> @event) =>
            throw new InvalidOperationException("Destination error");
    }

    [Fact]
    public async Task Events_are_forwarded_to_custom_destinations()
    {
        var (sdk, handler, _) = TestSupport.Create();
        var destination = new Recording();
        sdk.AddDestination(destination);

        await sdk.Send("multi-dest event");
        await sdk.FlushAsync();

        Assert.Single(handler.Requests);
        var forwarded = Assert.Single(destination.Events);
        Assert.Equal("multi-dest event", forwarded["message"]);
        Assert.Equal("info", forwarded["type"]);
    }

    [Fact]
    public async Task A_failing_destination_does_not_block_the_main_send_or_the_others()
    {
        var (sdk, handler, _) = TestSupport.Create();
        var good = new Recording();
        sdk.AddDestination(new Failing());
        sdk.AddDestination(good);

        await sdk.Send("should still send");
        await sdk.FlushAsync();

        Assert.Single(handler.Requests);
        Assert.Single(good.Events);
    }

    [Fact]
    public async Task Destinations_can_be_configured_in_options_and_removed()
    {
        var destination = new Recording();
        var (sdk, _, _) = TestSupport.Create(o => o.Destinations.Add(destination));
        Assert.Equal(1, sdk.DestinationCount);

        await sdk.Send("one");
        await sdk.FlushAsync();
        sdk.RemoveDestination(destination);
        await sdk.Send("two");
        await sdk.FlushAsync();

        Assert.Single(destination.Events);
        Assert.Equal(0, sdk.DestinationCount);
    }

    [Fact]
    public async Task Events_blocked_by_middleware_are_not_forwarded()
    {
        var (sdk, _, _) = TestSupport.Create();
        var destination = new Recording();
        sdk.AddDestination(destination);
        sdk.AddMiddleware(_ => null);

        await sdk.Send();
        await sdk.FlushAsync();

        Assert.Empty(destination.Events);
    }
}

public class DebugLogTests
{
    [Fact]
    public async Task Debug_option_records_events_and_http_results()
    {
        var (sdk, _, _) = TestSupport.Create(o => o.Debug = true);

        await sdk.Send("debug log test", "cat");

        var entries = sdk.DebugLog.Entries;
        Assert.Contains(entries, e => e.Type == "info" && e.Message == "cat: debug log test");
        Assert.Contains(entries, e => e.Type == "http" && e.Success && e.Message == "Sent 1 event(s)");
        // newest first
        Assert.Equal("http", entries[0].Type);
    }

    [Fact]
    public async Task Failed_delivery_is_logged_as_unsuccessful()
    {
        var handler = new CapturingHandler { Offline = true };
        var (sdk, _, _) = TestSupport.Create(o => o.Debug = true, handler);

        await sdk.Send();

        Assert.Contains(sdk.DebugLog.Entries, e => e.Type == "http" && !e.Success);
    }

    [Fact]
    public async Task OnDebugEvent_callback_receives_every_entry()
    {
        var received = new List<DevAllDebugEntry>();
        var (sdk, _, _) = TestSupport.Create(o =>
        {
            o.Debug = true;
            o.OnDebugEvent = received.Add;
        });

        await sdk.Send("callback");

        Assert.Contains(received, e => e.Message.Contains("callback"));
        Assert.Equal(sdk.DebugLog.Count, received.Count);
    }

    [Fact]
    public async Task Nothing_is_recorded_without_the_debug_option()
    {
        var called = false;
        var (sdk, _, _) = TestSupport.Create(o => o.OnDebugEvent = _ => called = true);

        await sdk.Send();

        Assert.Equal(0, sdk.DebugLog.Count);
        Assert.False(called);
    }

    [Fact]
    public async Task The_log_is_a_ring_buffer()
    {
        var (sdk, _, _) = TestSupport.Create(o => o.Debug = true);
        sdk.DebugLog.MaxEntries = 4;

        for (var i = 0; i < 5; i++) await sdk.Send($"m{i}");

        Assert.Equal(4, sdk.DebugLog.Count);
    }

    [Fact]
    public async Task A_throwing_debug_callback_does_not_break_tracking()
    {
        var (sdk, handler, _) = TestSupport.Create(o =>
        {
            o.Debug = true;
            o.OnDebugEvent = _ => throw new InvalidOperationException("bad callback");
        });

        await sdk.Send();

        Assert.Single(handler.Requests);
    }
}
