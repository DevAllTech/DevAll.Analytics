namespace DevAll.Analytics;

/// <summary>
/// App lifecycle states the host reports through <see cref="DevAllAnalytics.NotifyLifecycle"/>
/// (MAUI <c>Window.Resumed/Stopped</c>, WPF <c>Application.Activated/Deactivated</c>, ...).
/// They map to the same event names the Flutter SDK emits.
/// </summary>
public enum DevAllLifecycleState
{
    /// <summary>App is in the foreground (<c>app_resumed</c>); starts a session when none is active.</summary>
    Resumed,

    /// <summary>App went to the background (<c>app_paused</c>); ends the current session.</summary>
    Paused,

    /// <summary>App is shutting down (<c>app_detached</c>); ends the current session.</summary>
    Detached,

    /// <summary>App lost focus but may still be visible (<c>app_inactive</c>).</summary>
    Inactive,

    /// <summary>App is hidden (<c>app_hidden</c>).</summary>
    Hidden,
}
