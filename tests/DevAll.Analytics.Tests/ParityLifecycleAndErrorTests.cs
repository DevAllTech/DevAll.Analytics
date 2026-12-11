using System.Reflection;
using Xunit;

namespace DevAll.Analytics.Tests;

public class LifecycleTests
{
    [Fact]
    public async Task Enabling_lifecycle_sends_app_open_and_starts_a_session()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.EnableLifecycleTracking();
        await sdk.FlushAsync();

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal("info", evt.Str("type"));
        Assert.Equal("prod", evt.Str("environment"));
        Assert.Equal("lifecycle", evt.Str("category"));
        Assert.Equal("app_open", evt.Str("message"));
        Assert.Equal("app_open", evt.GetProperty("payload").Str("lifecycle_event"));
        Assert.NotNull(sdk.CurrentSessionId);
        Assert.Equal(sdk.CurrentSessionId, evt.Str("sessionId"));
    }

    [Fact]
    public async Task The_option_enables_lifecycle_at_construction()
    {
        var (sdk, handler, _) = TestSupport.Create(o => o.EnableLifecycleTracking = true);

        await sdk.FlushAsync();

        Assert.True(sdk.IsLifecycleTrackingEnabled);
        Assert.Equal("app_open", TestSupport.Events(handler).Single().Str("message"));
    }

    [Fact]
    public async Task Lifecycle_is_off_by_default()
    {
        var (sdk, handler, _) = TestSupport.Create();

        await sdk.FlushAsync();
        sdk.NotifyLifecycle(DevAllLifecycleState.Resumed);
        await sdk.FlushAsync();

        Assert.False(sdk.IsLifecycleTrackingEnabled);
        Assert.Empty(handler.Requests);
        Assert.Null(sdk.CurrentSessionId);
    }

    [Fact]
    public async Task Pause_ends_the_session_and_resume_starts_a_new_one()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();
        var first = sdk.CurrentSessionId;

        sdk.NotifyLifecycle(DevAllLifecycleState.Paused);
        Assert.Null(sdk.CurrentSessionId);

        sdk.NotifyLifecycle(DevAllLifecycleState.Resumed);
        var second = sdk.CurrentSessionId;
        await sdk.FlushAsync();

        Assert.NotNull(second);
        Assert.NotEqual(first, second);

        var events = TestSupport.Events(handler).ToDictionary(e => e.Str("message"));
        Assert.Equal(first, events["app_open"].Str("sessionId"));
        Assert.False(events["app_paused"].Has("sessionId")); // session ends before the event, like Flutter
        Assert.Equal(second, events["app_resumed"].Str("sessionId"));
    }

    [Fact]
    public async Task Resume_keeps_the_session_when_one_is_already_active()
    {
        var (sdk, _, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();
        var id = sdk.CurrentSessionId;

        sdk.NotifyLifecycle(DevAllLifecycleState.Resumed);
        await sdk.FlushAsync();

        Assert.Equal(id, sdk.CurrentSessionId);
    }

    [Theory]
    [InlineData(DevAllLifecycleState.Resumed, "app_resumed")]
    [InlineData(DevAllLifecycleState.Paused, "app_paused")]
    [InlineData(DevAllLifecycleState.Detached, "app_detached")]
    [InlineData(DevAllLifecycleState.Inactive, "app_inactive")]
    [InlineData(DevAllLifecycleState.Hidden, "app_hidden")]
    public async Task States_map_to_the_flutter_event_names(DevAllLifecycleState state, string name)
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();

        sdk.NotifyLifecycle(state);
        await sdk.FlushAsync();

        Assert.Contains(TestSupport.Events(handler), e => e.Str("message") == name);
    }

    [Fact]
    public async Task Inactive_and_hidden_do_not_touch_the_session()
    {
        var (sdk, _, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();
        var id = sdk.CurrentSessionId;

        sdk.NotifyLifecycle(DevAllLifecycleState.Inactive);
        sdk.NotifyLifecycle(DevAllLifecycleState.Hidden);
        await sdk.FlushAsync();

        Assert.Equal(id, sdk.CurrentSessionId);
    }

    [Fact]
    public async Task Dispose_sends_app_detached()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();

        await sdk.DisposeAsync();

        var messages = TestSupport.Events(handler).Select(e => e.Str("message")).ToList();
        Assert.Equal(new[] { "app_open", "app_detached" }, messages);
    }

    [Fact]
    public async Task Sync_Dispose_also_sends_app_detached()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();

        sdk.Dispose();

        Assert.Equal("app_detached", TestSupport.Events(handler).Last().Str("message"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Disabled_lifecycle_ignores_notifications_and_does_not_send_on_dispose()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.EnableLifecycleTracking();
        await sdk.FlushAsync();
        sdk.DisableLifecycleTracking();

        sdk.NotifyLifecycle(DevAllLifecycleState.Paused);
        await sdk.DisposeAsync();

        Assert.Equal(new[] { "app_open" }, TestSupport.Events(handler).Select(e => e.Str("message")));
    }

    [Fact]
    public async Task Enabling_twice_sends_app_open_once()
    {
        var (sdk, handler, _) = TestSupport.Create();

        sdk.EnableLifecycleTracking();
        sdk.EnableLifecycleTracking();
        await sdk.FlushAsync();

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task AutoEventsEnvironment_overrides_the_environment_of_automatic_events()
    {
        var (sdk, handler, _) = TestSupport.Create(o =>
        {
            o.EnableLifecycleTracking = true;
            o.AutoEventsEnvironment = DevAllEnvironment.Staging;
        });

        await sdk.FlushAsync();

        Assert.Equal("staging", TestSupport.Events(handler).Single().Str("environment"));
    }

    [Fact]
    public async Task Tracking_after_dispose_is_a_no_op()
    {
        var (sdk, handler, _) = TestSupport.Create();
        await sdk.DisposeAsync();

        await sdk.Send("late");

        Assert.Empty(handler.Requests);
    }
}

public class GlobalErrorCaptureTests
{
    private static void Invoke(DevAllAnalytics sdk, string method, params object[] args) =>
        typeof(DevAllAnalytics)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(sdk, args);

    private static InvalidOperationException Thrown(string message)
    {
        try { throw new InvalidOperationException(message); }
        catch (InvalidOperationException ex) { return ex; }
    }

    [Fact]
    public void Capture_is_opt_in_and_can_be_stopped()
    {
        var (sdk, _, _) = TestSupport.Create();
        Assert.False(sdk.IsCapturingErrors);

        sdk.CaptureUnhandledErrors();
        Assert.True(sdk.IsCapturingErrors);

        sdk.StopCapturingErrors();
        Assert.False(sdk.IsCapturingErrors);
    }

    [Fact]
    public void The_option_installs_the_handlers_and_dispose_removes_them()
    {
        var (sdk, _, _) = TestSupport.Create(o => o.CaptureUnhandledErrors = true);
        Assert.True(sdk.IsCapturingErrors);

        sdk.Dispose();

        Assert.False(sdk.IsCapturingErrors);
    }

    [Fact]
    public async Task Unhandled_exception_becomes_a_crash_platform_error_event()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.AddBreadcrumb("ui", "Clicked save");

        Invoke(sdk, "OnUnhandledException", null!, new UnhandledExceptionEventArgs(Thrown("boom"), false));
        await sdk.FlushAsync();

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal("error", evt.Str("type"));
        Assert.Equal("prod", evt.Str("environment"));
        Assert.Equal("crash.platform", evt.Str("category"));
        Assert.Equal("InvalidOperationException: boom", evt.Str("message"));

        var payload = evt.GetProperty("payload");
        Assert.Equal("platform", payload.Str("source"));
        Assert.Contains("Thrown", payload.Str("stackTrace"));
        Assert.Equal(1, payload.GetProperty("breadcrumbs").GetArrayLength());
        Assert.Equal(1, evt.GetProperty("breadcrumbs").GetArrayLength());
    }

    [Fact]
    public void A_terminating_unhandled_exception_is_delivered_before_returning()
    {
        var (sdk, handler, _) = TestSupport.Create();

        Invoke(sdk, "OnUnhandledException", null!, new UnhandledExceptionEventArgs(Thrown("fatal"), true));

        // No FlushAsync here: the process would be dying, so the handler itself waits for the send.
        Assert.Equal("crash.platform", TestSupport.Events(handler).Single().Str("category"));
    }

    [Fact]
    public async Task Unobserved_task_exception_is_reported_without_marking_it_observed()
    {
        var (sdk, handler, _) = TestSupport.Create();
        var args = new UnobservedTaskExceptionEventArgs(new AggregateException(Thrown("task failed")));

        Invoke(sdk, "OnUnobservedTaskException", null!, args);
        await sdk.FlushAsync();

        var evt = TestSupport.Events(handler).Single();
        Assert.Equal("crash.task", evt.Str("category"));
        Assert.Equal("InvalidOperationException: task failed", evt.Str("message"));
        Assert.False(args.Observed); // default runtime behaviour is untouched
    }

    [Fact]
    public async Task A_non_exception_object_is_still_reported()
    {
        var (sdk, handler, _) = TestSupport.Create();

        Invoke(sdk, "OnUnhandledException", null!, new UnhandledExceptionEventArgs("plain string", false));
        await sdk.FlushAsync();

        Assert.Contains("plain string", TestSupport.Events(handler).Single().Str("message"));
    }

    [Fact]
    public async Task Crash_events_respect_consent()
    {
        var (sdk, handler, _) = TestSupport.Create();
        sdk.SetConsent(false);

        sdk.ReportCapturedError(Thrown("x"), "platform", waitForDelivery: false);
        await sdk.FlushAsync();

        Assert.Empty(handler.Requests);
    }
}
