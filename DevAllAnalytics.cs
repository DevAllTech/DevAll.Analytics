using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevAll.Analytics
{
    public enum DevAllEventType { Error, Warning, Info, Log, Metric, Custom }
    public enum DevAllEnvironment { Dev, Staging, Prod }

    /// <summary>
    /// Official DevAll Tech Analytics SDK for .NET. Sends categorized events
    /// (errors, logs, metrics, ...) to the DevAll Analytics platform, with
    /// optional batching, automatic retry with exponential backoff, a persistent
    /// offline queue, user identity, sessions, breadcrumbs, global error capture,
    /// sampling, rate limiting, consent, screen tracking, gzip and extra destinations.
    /// Feature parity with the Flutter SDK <c>devall_analytics</c>; the JSON sent to the API
    /// is the same.
    /// </summary>
    public class DevAllAnalytics : IAsyncDisposable, IDisposable
    {
        private const string DefaultBaseUrl = "https://api-analytics.devalltech.dev/api/v1";
        private const int MaxMessageLength = 500;
        private const int MaxBatchSize = 100;     // API limit per /events/batch request
        private const int OfflineChunkSize = 25;  // offline retry sends in chunks (same as Flutter)

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly string _projectToken;
        private readonly string _baseUrl;
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly int _maxRetries;

        private readonly bool _batchEnabled;
        private readonly int _batchSize;
        private readonly List<Dictionary<string, object?>> _queue = new();
        private readonly object _queueLock = new();
        private readonly Timer? _flushTimer;

        private readonly double _samplingRate;
        private readonly bool _compressionEnabled;
        private readonly DevAllEnvironment _autoEventsEnvironment;
        private readonly TimeSpan? _sessionTimeout;

        private readonly DevAllUserIdentity _identity = new();
        private readonly DevAllSessionManager _session;
        private readonly DevAllBreadcrumbs _breadcrumbs;
        private readonly DevAllRateLimiter _rateLimiter;
        private readonly DevAllMiddlewareManager _middleware = new();
        private readonly DevAllDestinationManager _destinations = new();
        private readonly DevAllConsentManager _consent;
        private readonly DevAllScreenTracker _screen;
        private readonly DevAllOfflineStorage? _offline;
        private readonly Timer? _offlineTimer;

        private readonly bool _debugEnabled;
        private readonly Action<DevAllDebugEntry>? _onDebugEvent;

        // Fire-and-forget work (lifecycle/crash/screen events, destinations, offline retries).
        // FlushAsync awaits it so "flush" really means "everything started so far was sent".
        private readonly ConcurrentDictionary<Task, byte> _pending = new();

        private readonly object _stateLock = new();
        private DateTime? _lastActivity;
        private int _isRetryingOffline;
        private bool _lifecycleEnabled;
        private bool _capturingErrors;
        private bool _networkListenerActive;
        private bool _disposed;
        private int _disposeStarted;

        /// <summary>
        /// Creates a new SDK instance.
        /// </summary>
        /// <param name="projectToken">Your project token from DevAll Tech. Required.</param>
        /// <param name="options">Optional configuration (base URL, batching, HTTP client, ...).</param>
        public DevAllAnalytics(string projectToken, DevAllAnalyticsOptions? options = null)
        {
            if (string.IsNullOrWhiteSpace(projectToken))
                throw new ArgumentException("projectToken must not be null or empty.", nameof(projectToken));

            options ??= new DevAllAnalyticsOptions();

            _projectToken = projectToken;
            _baseUrl = (options.BaseUrl ?? DefaultBaseUrl).TrimEnd('/');
            _maxRetries = Math.Max(0, options.MaxRetries);

            if (options.HttpClient != null)
            {
                _httpClient = options.HttpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient();
                _ownsHttpClient = true;
            }

            _batchEnabled = options.EnableBatch;
            _batchSize = Math.Clamp(options.BatchSize, 1, MaxBatchSize);
            _samplingRate = double.IsNaN(options.SamplingRate) ? 1.0 : Math.Clamp(options.SamplingRate, 0.0, 1.0);
            _compressionEnabled = options.EnableCompression;
            _autoEventsEnvironment = options.AutoEventsEnvironment;
            _sessionTimeout = options.SessionTimeout is { } timeout && timeout > TimeSpan.Zero ? timeout : null;
            _debugEnabled = options.Debug;
            _onDebugEvent = options.OnDebugEvent;

            _session = new DevAllSessionManager(() => Clock());
            _breadcrumbs = new DevAllBreadcrumbs(options.MaxBreadcrumbs, () => Clock());
            _rateLimiter = new DevAllRateLimiter(options.MaxEventsPerMinute, () => Clock());
            _screen = new DevAllScreenTracker(() => Clock());

            var storageDirectory = ResolveStorageDirectory(options.StorageDirectory);
            _consent = new DevAllConsentManager(storageDirectory, LogSdk);

            if (options.OnBeforeSend != null) _middleware.Add(options.OnBeforeSend);
            foreach (var destination in options.Destinations) _destinations.Add(destination);

            if (_batchEnabled && options.FlushInterval > TimeSpan.Zero)
            {
                _flushTimer = new Timer(
                    _ => _ = FlushAsync(),
                    null,
                    options.FlushInterval,
                    options.FlushInterval);
            }

            if (options.EnableOffline)
            {
                _offline = new DevAllOfflineStorage(storageDirectory, options.MaxOfflineEvents, LogSdk);

                if (options.OfflineRetryInterval > TimeSpan.Zero)
                {
                    _offlineTimer = new Timer(
                        _ => RunInBackground(RetryOfflineEventsAsync),
                        null,
                        options.OfflineRetryInterval,
                        options.OfflineRetryInterval);
                }

                if (options.RetryOnNetworkChange) SubscribeNetworkChanges();

                // Try to drain the offline queue as soon as the SDK starts.
                RunInBackground(RetryOfflineEventsAsync);
            }

            if (options.CaptureUnhandledErrors) CaptureUnhandledErrors();
            if (options.EnableLifecycleTracking) EnableLifecycleTracking();
        }

        /// <summary>Clock used for every timestamp the SDK generates. Replaceable in tests.</summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        /// <summary>Source of randomness for sampling (0.0 inclusive to 1.0 exclusive). Replaceable in tests.</summary>
        internal Func<double> RandomSource { get; set; } = () => Random.Shared.NextDouble();

        // ─── User identity ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Identifies the current user. Every subsequent event carries <c>userId</c> and, when
        /// any trait is set, <c>userTraits</c> (<c>email</c>, <c>name</c> and <paramref name="traits"/>).
        /// </summary>
        /// <exception cref="ArgumentException">When <paramref name="userId"/> is empty.</exception>
        public void Identify(
            string userId,
            string? email = null,
            string? name = null,
            IDictionary<string, object?>? traits = null)
        {
            var merged = traits is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(traits);
            if (email != null) merged["email"] = email;
            if (name != null) merged["name"] = name;

            _identity.Identify(userId, merged);
            LogSdk($"User identified as {userId}");
        }

        /// <summary>Clears the current user identity (e.g. on logout).</summary>
        public void ClearIdentity() => _identity.Clear();

        /// <summary>The current userId, or null when nobody is identified.</summary>
        public string? CurrentUserId => _identity.UserId;

        // ─── Sessions ─────────────────────────────────────────────────────────────────────

        /// <summary>Starts a new session and returns its id. The id is added to every event.</summary>
        public string StartSession()
        {
            var id = _session.Start();
            LogSdk($"Session started ({id})");
            return id;
        }

        /// <summary>Ends the current session.</summary>
        public void EndSession()
        {
            var id = _session.SessionId;
            _session.End();
            if (id != null) LogSdk($"Session ended ({id})");
        }

        /// <summary>The current sessionId, or null when no session is active.</summary>
        public string? CurrentSessionId => _session.SessionId;

        // ─── Breadcrumbs ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Adds a breadcrumb (kept in a circular buffer, default 50) that is sent with error events.
        /// Every tracked event and every <see cref="TrackScreen"/> call also adds one automatically.
        /// </summary>
        /// <param name="category">Breadcrumb category (e.g. <c>ui</c>, <c>navigation</c>).</param>
        /// <param name="message">What happened.</param>
        /// <param name="data">Optional extra data (dictionary or anonymous object).</param>
        public void AddBreadcrumb(string category, string message, object? data = null)
            => _breadcrumbs.Add(category, message, data);

        /// <summary>Removes all breadcrumbs.</summary>
        public void ClearBreadcrumbs() => _breadcrumbs.Clear();

        /// <summary>Current breadcrumbs, oldest first.</summary>
        public IReadOnlyList<DevAllBreadcrumb> Breadcrumbs => _breadcrumbs.Snapshot();

        // ─── Global error capture ─────────────────────────────────────────────────────────

        /// <summary>
        /// Opt-in: reports unhandled exceptions (<see cref="AppDomain.UnhandledException"/>, category
        /// <c>crash.platform</c>) and unobserved task exceptions
        /// (<see cref="TaskScheduler.UnobservedTaskException"/>, category <c>crash.task</c>) as
        /// <c>error</c> events. It only listens: it never marks exceptions as observed, so the
        /// application's default behaviour is unchanged. Handlers are removed by
        /// <see cref="StopCapturingErrors"/> and by <c>Dispose</c>.
        /// </summary>
        public void CaptureUnhandledErrors()
        {
            lock (_stateLock)
            {
                if (_capturingErrors || _disposed) return;
                _capturingErrors = true;
            }

            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            LogSdk("Global error handlers installed.");
        }

        /// <summary>Removes the global error handlers installed by <see cref="CaptureUnhandledErrors"/>.</summary>
        public void StopCapturingErrors()
        {
            lock (_stateLock)
            {
                if (!_capturingErrors) return;
                _capturingErrors = false;
            }

            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        }

        /// <summary>Whether the global error handlers are currently installed.</summary>
        public bool IsCapturingErrors
        {
            get { lock (_stateLock) return _capturingErrors; }
        }

        private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception
                ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown error");
            // When the runtime is terminating we must send before the process dies.
            ReportCapturedError(exception, "platform", waitForDelivery: e.IsTerminating);
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            ReportCapturedError(e.Exception.InnerException ?? e.Exception, "task", waitForDelivery: false);
        }

        /// <summary>Builds and sends the <c>crash.&lt;source&gt;</c> error event (same shape as Flutter).</summary>
        internal void ReportCapturedError(Exception exception, string source, bool waitForDelivery)
        {
            try
            {
                var payload = new Dictionary<string, object?> { ["source"] = source };
                if (exception.StackTrace != null) payload["stackTrace"] = exception.StackTrace;
                payload["breadcrumbs"] = _breadcrumbs.ToJsonList();

                var task = TrackEventAsync(
                    DevAllEventType.Error,
                    _autoEventsEnvironment,
                    $"crash.{source}",
                    $"{exception.GetType().Name}: {exception.Message}",
                    payload);

                if (waitForDelivery)
                {
                    try
                    {
                        task.Wait(TimeSpan.FromSeconds(3));
                        FlushAsync().Wait(TimeSpan.FromSeconds(3));
                    }
                    catch
                    {
                        // The process is going down anyway.
                    }
                }
                else
                {
                    Track(task);
                }
            }
            catch
            {
                // Error reporting must never throw from an error handler.
            }
        }

        // ─── Lifecycle ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Opt-in automatic lifecycle tracking. Sends <c>app_open</c> now (starting a session when none
        /// is active) and <c>app_detached</c> on <c>Dispose</c> or process exit. The host reports
        /// background/foreground changes through <see cref="NotifyLifecycle"/>.
        /// Events use category <c>lifecycle</c>, message = event name, payload <c>{lifecycle_event}</c>.
        /// </summary>
        public void EnableLifecycleTracking()
        {
            lock (_stateLock)
            {
                if (_lifecycleEnabled || _disposed) return;
                _lifecycleEnabled = true;
            }

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            HandleLifecycle("app_open");
        }

        /// <summary>Stops lifecycle tracking.</summary>
        public void DisableLifecycleTracking()
        {
            lock (_stateLock)
            {
                if (!_lifecycleEnabled) return;
                _lifecycleEnabled = false;
            }

            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        }

        /// <summary>Whether lifecycle tracking is enabled.</summary>
        public bool IsLifecycleTrackingEnabled
        {
            get { lock (_stateLock) return _lifecycleEnabled; }
        }

        /// <summary>
        /// Lets the host report app state changes (call from MAUI/WPF/WinForms/Blazor Hybrid hooks).
        /// <see cref="DevAllLifecycleState.Resumed"/> starts a session if none is active;
        /// <see cref="DevAllLifecycleState.Paused"/> and <see cref="DevAllLifecycleState.Detached"/> end it.
        /// Ignored unless lifecycle tracking is enabled.
        /// </summary>
        public void NotifyLifecycle(DevAllLifecycleState state)
        {
            if (!IsLifecycleTrackingEnabled) return;

            HandleLifecycle(state switch
            {
                DevAllLifecycleState.Resumed => "app_resumed",
                DevAllLifecycleState.Paused => "app_paused",
                DevAllLifecycleState.Detached => "app_detached",
                DevAllLifecycleState.Inactive => "app_inactive",
                DevAllLifecycleState.Hidden => "app_hidden",
                _ => throw new ArgumentOutOfRangeException(nameof(state)),
            });
        }

        private void HandleLifecycle(string name)
        {
            // Session follows lifecycle exactly like the Flutter SDK: it is started on
            // open/resume and ended *before* the pause/detach event is built.
            if (name == "app_open" || name == "app_resumed")
            {
                if (_session.SessionId == null) StartSession();
            }
            else if (name == "app_paused" || name == "app_detached")
            {
                EndSession();
            }

            Track(TrackEventAsync(
                DevAllEventType.Info,
                _autoEventsEnvironment,
                "lifecycle",
                name,
                new Dictionary<string, object?> { ["lifecycle_event"] = name }));
        }

        private void OnProcessExit(object? sender, EventArgs e)
        {
            bool enabled;
            lock (_stateLock) enabled = _lifecycleEnabled && !_disposed;
            if (!enabled) return;

            try
            {
                HandleLifecycle("app_detached");
                FlushAsync().Wait(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Best effort while the process is exiting.
            }
        }

        // ─── Screens ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Tracks a screen view: adds <c>screen</c> to subsequent events, adds a navigation breadcrumb and
        /// automatically ends the previous screen, sending a <c>metric</c> event
        /// (category <c>screen_view</c>, payload <c>{screen, durationMs}</c>).
        /// </summary>
        public void TrackScreen(string screenName)
        {
            _screen.OnScreenEnd = OnScreenEnded;
            _screen.TrackScreen(screenName);
            AddBreadcrumb("navigation", $"Screen: {screenName}");
            LogSdk($"Screen view started: {screenName}");
        }

        /// <summary>Ends the current screen (sends its duration) and clears <see cref="CurrentScreen"/>.</summary>
        public void EndScreen()
        {
            _screen.OnScreenEnd = OnScreenEnded;
            _screen.EndScreen();
        }

        /// <summary>The current screen name, or null.</summary>
        public string? CurrentScreen => _screen.CurrentScreen;

        private void OnScreenEnded(string name, TimeSpan duration)
        {
            Track(TrackEventAsync(
                DevAllEventType.Metric,
                _autoEventsEnvironment,
                "screen_view",
                $"Screen ended: {name}",
                new Dictionary<string, object?>
                {
                    ["screen"] = name,
                    ["durationMs"] = (long)duration.TotalMilliseconds,
                }));
        }

        // ─── Middleware (OnBeforeSend) ────────────────────────────────────────────────────

        /// <summary>
        /// Adds an <c>OnBeforeSend</c> hook. It receives the event map (keys as sent to the API) and may
        /// modify it, return it as is, or return <c>null</c> to block the event. When any hook is
        /// registered, <c>payload</c>/<c>deviceInfo</c> arrive as editable
        /// <c>Dictionary&lt;string, object?&gt;</c>. A hook that throws blocks the event.
        /// </summary>
        public void AddMiddleware(DevAllEventMiddleware middleware) => _middleware.Add(middleware);

        /// <summary>Removes a specific hook.</summary>
        public void RemoveMiddleware(DevAllEventMiddleware middleware) => _middleware.Remove(middleware);

        /// <summary>Removes every hook (including <see cref="DevAllAnalyticsOptions.OnBeforeSend"/>).</summary>
        public void ClearMiddleware() => _middleware.Clear();

        // ─── Consent ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Records the user's consent and persists it. While revoked (<c>false</c>) every event is
        /// dropped. With no decision recorded, tracking is allowed (opt-out model, as in Flutter).
        /// </summary>
        public void SetConsent(bool granted) => _consent.SetConsent(granted);

        /// <summary>The recorded consent, or null when the user has not decided yet.</summary>
        public bool? IsConsentGranted() => _consent.IsConsentGranted;

        /// <summary>Whether tracking is currently allowed.</summary>
        public bool IsTrackingAllowed => _consent.IsTrackingAllowed;

        // ─── Destinations ─────────────────────────────────────────────────────────────────

        /// <summary>Forwards every tracked event also to <paramref name="destination"/>.</summary>
        public void AddDestination(IDevAllEventDestination destination)
        {
            _destinations.Add(destination);
            LogSdk($"Destination added: {destination.Name}");
        }

        /// <summary>Stops forwarding to <paramref name="destination"/>.</summary>
        public void RemoveDestination(IDevAllEventDestination destination) => _destinations.Remove(destination);

        /// <summary>Number of registered destinations.</summary>
        public int DestinationCount => _destinations.Count;

        // ─── Debug ────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Recent SDK activity (newest first). Only filled when <see cref="DevAllAnalyticsOptions.Debug"/>
        /// is enabled. This is the .NET replacement for the Flutter debug overlay.
        /// </summary>
        public DevAllDebugLog DebugLog { get; } = new();

        private void Log(string type, string message, bool success = true)
        {
            if (!_debugEnabled) return;

            var entry = new DevAllDebugEntry(type, message, success, DateTime.Now);
            DebugLog.Add(entry);
            System.Diagnostics.Debug.WriteLine($"DevAllAnalytics [{type}] {message}");

            try { _onDebugEvent?.Invoke(entry); }
            catch { /* a faulty debug callback must never affect tracking */ }
        }

        private void LogSdk(string message) => Log("sdk", message);

        // ─── Core event tracking ──────────────────────────────────────────────────────────

        /// <summary>
        /// Tracks an analytics event. When batching is enabled the event is queued
        /// and sent with the next flush; otherwise it is sent immediately.
        /// The event is dropped when consent is revoked, when it is sampled out, when the
        /// rate limit is exceeded or when an <c>OnBeforeSend</c> hook blocks it.
        /// </summary>
        public async Task TrackEventAsync(
            DevAllEventType type,
            DevAllEnvironment environment,
            string category,
            string message,
            object payload,
            object? deviceInfo = null,
            DateTime? timestamp = null,
            string? ip = null)
        {
            if (_disposed) return;

            ApplySessionTimeout();

            if (!_consent.IsTrackingAllowed)
            {
                LogSdk("Event blocked (consent not granted).");
                return;
            }

            if (_samplingRate < 1.0 && (_samplingRate <= 0.0 || RandomSource() > _samplingRate))
            {
                LogSdk("Event sampled out.");
                return;
            }

            if (!_rateLimiter.AllowEvent())
            {
                LogSdk("Rate limit exceeded. Event dropped.");
                return;
            }

            object? payloadValue = payload;
            object? deviceInfoValue = deviceInfo ?? DevAllSystemInfo.GetDefaultDeviceInfo();
            if (_middleware.Count > 0)
            {
                payloadValue = DevAllMiddlewareManager.ToEditable(payloadValue);
                deviceInfoValue = DevAllMiddlewareManager.ToEditable(deviceInfoValue);
            }

            var body = new Dictionary<string, object?>
            {
                ["deviceId"] = DevAllDeviceIdentity.GetOrCreateDeviceId(),
                ["timestamp"] = DevAllFormat.Iso(timestamp ?? Clock()),
                ["type"] = DevAllFormat.Name(type),
                ["environment"] = DevAllFormat.Name(environment),
                ["category"] = category,
                ["message"] = Truncate(message, MaxMessageLength),
                ["payload"] = payloadValue,
                ["deviceInfo"] = deviceInfoValue,
            };

            // Omit ip entirely when not provided (never send a fake/placeholder ip).
            if (ip != null) body["ip"] = ip;

            // Enrich with user identity, session and screen.
            _identity.AppendTo(body);
            _session.AppendTo(body);
            _screen.AppendTo(body);

            // Breadcrumbs travel with error events.
            if (type == DevAllEventType.Error) body["breadcrumbs"] = _breadcrumbs.ToJsonList();

            // OnBeforeSend / middleware chain.
            if (_middleware.Count > 0)
            {
                var processed = _middleware.Process(body, LogSdk);
                if (processed == null) return;
                body = processed;
            }

            // This event becomes a breadcrumb for the ones that come after it.
            _breadcrumbs.Add(category, message);

            Log(DevAllFormat.Name(type), $"{category}: {message}");

            // Forward to additional destinations without delaying the DevAll delivery.
            if (_destinations.Count > 0) Track(_destinations.ForwardAsync(body, LogSdk));

            if (_batchEnabled)
            {
                List<Dictionary<string, object?>>? toFlush = null;
                lock (_queueLock)
                {
                    _queue.Add(body);
                    if (_queue.Count >= _batchSize)
                    {
                        toFlush = new List<Dictionary<string, object?>>(_queue);
                        _queue.Clear();
                    }
                }

                if (toFlush != null) await SendEventsAsync(toFlush).ConfigureAwait(false);
            }
            else
            {
                await SendEventsAsync(new List<Dictionary<string, object?>> { body }).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Waits for events started in the background (lifecycle, crashes, screens, destinations) and
        /// sends everything currently queued for batching. No-op when there is nothing to do.
        /// </summary>
        public async Task FlushAsync()
        {
            await WaitForBackgroundWorkAsync().ConfigureAwait(false);

            List<Dictionary<string, object?>> events;
            lock (_queueLock)
            {
                if (_queue.Count == 0) return;
                events = new List<Dictionary<string, object?>>(_queue);
                _queue.Clear();
            }

            await SendEventsAsync(events).ConfigureAwait(false);
        }

        /// <summary>
        /// Number of events currently queued for batching. Exposed for inspection/testing.
        /// </summary>
        public int QueueLength
        {
            get { lock (_queueLock) { return _queue.Count; } }
        }

        // ─── Offline queue ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Retries every event stored offline (in chunks of 25). Called automatically when the SDK starts,
        /// periodically and when the network comes back; call it manually if you detect connectivity yourself.
        /// Stops at the first failure and keeps the remaining events.
        /// </summary>
        public async Task RetryOfflineEventsAsync()
        {
            if (_offline == null || _disposed) return;
            if (Interlocked.Exchange(ref _isRetryingOffline, 1) == 1) return;

            try
            {
                var stored = _offline.LoadEvents();
                if (stored.Count == 0) return;

                LogSdk($"Retrying {stored.Count} offline event(s)...");

                var failed = new List<Dictionary<string, object?>>();
                for (var i = 0; i < stored.Count; i += OfflineChunkSize)
                {
                    var chunk = stored.GetRange(i, Math.Min(OfflineChunkSize, stored.Count - i));
                    if (!await SendEventsRawAsync(chunk).ConfigureAwait(false))
                    {
                        // First failure means we are still offline: keep everything not yet sent.
                        failed.AddRange(stored.GetRange(i, stored.Count - i));
                        break;
                    }
                }

                _offline.ReplaceProcessed(stored.Count, failed);
                if (failed.Count == 0) LogSdk("All offline events sent successfully.");
            }
            finally
            {
                Interlocked.Exchange(ref _isRetryingOffline, 0);
            }
        }

        /// <summary>Number of events currently stored offline (0 when offline support is disabled).</summary>
        public int OfflinePendingCount => _offline?.PendingCount ?? 0;

        /// <summary>Deletes every event stored offline.</summary>
        public void ClearOfflineEvents() => _offline?.Clear();

        private void SubscribeNetworkChanges()
        {
            try
            {
                NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
                _networkListenerActive = true;
            }
            catch (Exception ex)
            {
                // Some platforms do not support the API; the periodic retry still works.
                LogSdk($"Network change listener unavailable: {ex.Message}");
            }
        }

        private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
            => HandleNetworkAvailabilityChanged(e.IsAvailable);

        /// <summary>Reacts to a connectivity change: when the network is back, drain the offline queue.</summary>
        internal void HandleNetworkAvailabilityChanged(bool isAvailable)
        {
            if (!isAvailable || _disposed) return;
            LogSdk("Network available. Retrying offline events.");
            RunInBackground(RetryOfflineEventsAsync);
        }

        // ─── Sending ──────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Sends one or more events, choosing the single or batch endpoint, with
        /// retry and exponential backoff on transient (5xx / network) failures.
        /// On final failure the events are saved offline (when enabled).
        /// Failures are swallowed so analytics never breaks the host application.
        /// </summary>
        private async Task SendEventsAsync(List<Dictionary<string, object?>> events)
        {
            if (events.Count == 0) return;

            var success = await SendEventsRawAsync(events).ConfigureAwait(false);

            Log(
                "http",
                success ? $"Sent {events.Count} event(s)" : $"Failed to send {events.Count} event(s)",
                success);

            if (!success && _offline != null) _offline.SaveEvents(events);
        }

        /// <summary>
        /// Sends events and returns true on success, false on a failure worth retrying later
        /// (network error or 5xx after all retries). 4xx counts as handled (bad data) so it is not
        /// saved offline. Does not touch offline storage.
        /// </summary>
        private async Task<bool> SendEventsRawAsync(IReadOnlyList<Dictionary<string, object?>> events)
        {
            if (events.Count == 0) return true;

            var isBatch = events.Count > 1;
            var url = isBatch ? $"{_baseUrl}/events/batch" : $"{_baseUrl}/events";
            var json = isBatch
                ? JsonSerializer.Serialize(new { events }, JsonOptions)
                : JsonSerializer.Serialize(events[0], JsonOptions);

            var bytes = Encoding.UTF8.GetBytes(json);
            var gzipped = false;
            if (_compressionEnabled)
            {
                try
                {
                    bytes = Gzip(bytes);
                    gzipped = true;
                }
                catch
                {
                    // Fall back to the uncompressed body.
                }
            }

            for (var attempt = 0; attempt <= _maxRetries; attempt++)
            {
                try
                {
                    using var content = new ByteArrayContent(bytes);
                    // Explicit "application/json" WITHOUT a charset parameter. Some
                    // servers reject "application/json; charset=utf-8" during body
                    // validation, which is what StringContent(...) would produce.
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    if (gzipped) content.Headers.ContentEncoding.Add("gzip");

                    using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
                    request.Headers.TryAddWithoutValidation("x-project-token", _projectToken);

                    using var response = await _httpClient.SendAsync(request).ConfigureAwait(false);
                    var status = (int)response.StatusCode;

                    if (status < 400) return true; // success

                    if (status >= 500 && attempt < _maxRetries)
                    {
                        await Task.Delay(BackoffDelay(attempt)).ConfigureAwait(false);
                        continue;
                    }

                    // 4xx: bad data - retrying won't help and it must not be queued offline.
                    if (status < 500)
                    {
                        LogSdk($"API error: {status}");
                        return true;
                    }

                    LogSdk($"API error: {status}");
                    return false;
                }
                catch (Exception) when (attempt < _maxRetries)
                {
                    await Task.Delay(BackoffDelay(attempt)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Final network failure: give up (the caller decides about offline storage).
                    LogSdk($"Failed to send event: {ex.Message}");
                    return false;
                }
            }

            return false;
        }

        private static byte[] Gzip(byte[] input)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                gzip.Write(input, 0, input.Length);
            }

            return output.ToArray();
        }

        // Exponential backoff (1s, 2s, 4s, ...), capped at 64s to avoid overflow
        // and unbounded waits when MaxRetries is configured high.
        private static TimeSpan BackoffDelay(int attempt)
        {
            var exponent = Math.Min(attempt, 6);
            return TimeSpan.FromSeconds(1 << exponent);
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length > max ? value.Substring(0, max) : value;
        }

        private static string ResolveStorageDirectory(string? configured)
        {
            if (!string.IsNullOrWhiteSpace(configured)) return configured;

            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
            return Path.Combine(baseDir, "DevAllAnalytics");
        }

        // With a SessionTimeout, an event after a long silence starts a fresh session.
        private void ApplySessionTimeout()
        {
            if (_sessionTimeout is not { } timeout) return;

            var now = Clock();
            bool expired;
            lock (_stateLock)
            {
                expired = _lastActivity is { } last && now - last > timeout;
                _lastActivity = now;
            }

            if (expired && _session.SessionId != null)
            {
                EndSession();
                StartSession();
            }
        }

        // ─── Background work ──────────────────────────────────────────────────────────────

        private void Track(Task task)
        {
            _pending[task] = 0;
            task.ContinueWith(
                t =>
                {
                    _pending.TryRemove(t, out _);
                    _ = t.Exception; // observe: background failures must never surface
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private void RunInBackground(Func<Task> work) => Track(Task.Run(work));

        private async Task WaitForBackgroundWorkAsync()
        {
            // A few passes: finished work can start more (e.g. a screen event while flushing).
            for (var pass = 0; pass < 3; pass++)
            {
                var snapshot = _pending.Keys.ToArray();
                if (snapshot.Length == 0) return;

                try { await Task.WhenAll(snapshot).ConfigureAwait(false); }
                catch { /* failures are observed in Track */ }
            }
        }

        // ─── Dispose ──────────────────────────────────────────────────────────────────────

        private void BeginDispose()
        {
            _flushTimer?.Dispose();
            _offlineTimer?.Dispose();

            if (_networkListenerActive)
            {
                NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
                _networkListenerActive = false;
            }

            StopCapturingErrors();

            bool wasLifecycleEnabled;
            lock (_stateLock)
            {
                wasLifecycleEnabled = _lifecycleEnabled;
                _lifecycleEnabled = false;
            }

            if (wasLifecycleEnabled)
            {
                AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                HandleLifecycle("app_detached");
            }
        }

        private void FinishDispose()
        {
            _disposed = true;
            if (_ownsHttpClient) _httpClient.Dispose();
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Flushes pending events, sends <c>app_detached</c> when lifecycle tracking is on,
        /// removes global handlers and disposes owned resources.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) == 1) return;

            BeginDispose();
            await FlushAsync().ConfigureAwait(false);
            FinishDispose();
        }

        /// <summary>
        /// Synchronous dispose. Prefer <see cref="DisposeAsync"/> when possible.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) == 1) return;

            BeginDispose();
            try { FlushAsync().GetAwaiter().GetResult(); } catch { /* best effort */ }
            FinishDispose();
        }
    }
}
