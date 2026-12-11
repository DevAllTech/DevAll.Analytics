namespace DevAll.Analytics
{
    /// <summary>
    /// Optional configuration for <see cref="DevAllAnalytics"/>.
    /// </summary>
    public class DevAllAnalyticsOptions
    {
        /// <summary>
        /// Custom API base URL (without trailing slash), e.g. for self-hosted or
        /// staging environments. Defaults to the DevAll production endpoint.
        /// </summary>
        public string? BaseUrl { get; set; }

        /// <summary>
        /// Custom <see cref="System.Net.Http.HttpClient"/> (useful for testing or
        /// connection reuse). If null, an internal client is created and owned by
        /// the SDK and disposed together with it.
        /// </summary>
        public HttpClient? HttpClient { get; set; }

        /// <summary>
        /// Enables event batching. When true, events are queued and sent together
        /// to <c>/events/batch</c> instead of one request per event.
        /// </summary>
        public bool EnableBatch { get; set; } = false;

        /// <summary>
        /// Number of queued events that triggers an automatic flush. Default: 10.
        /// Values above 100 are clamped to 100 (the API rejects larger batches).
        /// </summary>
        public int BatchSize { get; set; } = 10;

        /// <summary>
        /// Maximum time between automatic flushes while batching. Default: 30s.
        /// Set to <see cref="TimeSpan.Zero"/> to disable the periodic flush timer.
        /// </summary>
        public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Maximum retry attempts for transient (5xx / network) failures, using
        /// exponential backoff. Default: 3.
        /// </summary>
        public int MaxRetries { get; set; } = 3;

        // ---- Offline queue ---------------------------------------------------------------

        /// <summary>
        /// Persist events that could not be delivered (network error or 5xx after all retries)
        /// and retry them later. Default: true (same as the Flutter SDK).
        /// </summary>
        public bool EnableOffline { get; set; } = true;

        /// <summary>
        /// How often the offline queue is retried. Default: 2 minutes. The queue is also retried
        /// when the SDK starts and when the network becomes available again.
        /// </summary>
        public TimeSpan OfflineRetryInterval { get; set; } = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Maximum number of events kept offline (oldest are dropped first). Default: 500.
        /// </summary>
        public int MaxOfflineEvents { get; set; } = 500;

        /// <summary>
        /// Directory used for the offline queue and the consent flag. Defaults to
        /// <c>LocalApplicationData/DevAllAnalytics</c> (falls back to the temp directory).
        /// </summary>
        public string? StorageDirectory { get; set; }

        /// <summary>
        /// Retry the offline queue when <see cref="System.Net.NetworkInformation.NetworkChange"/>
        /// reports the network is available again. Default: true. Ignored when
        /// <see cref="EnableOffline"/> is false.
        /// </summary>
        public bool RetryOnNetworkChange { get; set; } = true;

        // ---- Sampling / rate limiting ----------------------------------------------------

        /// <summary>
        /// Fraction of events that are sent, from 0.0 to 1.0 (values outside are clamped).
        /// Default: 1.0 (send everything).
        /// </summary>
        public double SamplingRate { get; set; } = 1.0;

        /// <summary>
        /// Maximum events accepted per minute; the excess is silently dropped.
        /// 0 disables rate limiting (default).
        /// </summary>
        public int MaxEventsPerMinute { get; set; } = 0;

        // ---- Breadcrumbs / compression ---------------------------------------------------

        /// <summary>
        /// Maximum breadcrumbs kept in the circular buffer (sent with error events). Default: 50.
        /// </summary>
        public int MaxBreadcrumbs { get; set; } = 50;

        /// <summary>
        /// Gzip-compress request bodies and send <c>Content-Encoding: gzip</c>. Default: false.
        /// </summary>
        public bool EnableCompression { get; set; } = false;

        // ---- Automatic events (lifecycle, crashes, screens) -----------------------------

        /// <summary>
        /// Starts lifecycle tracking at construction: <c>app_open</c> is sent (and a session
        /// started) right away, and <c>app_detached</c> is sent on <c>Dispose</c>/process exit.
        /// Opt-in, because lifecycle events count toward the plan quota. Equivalent to calling
        /// <see cref="DevAllAnalytics.EnableLifecycleTracking"/>. Default: false.
        /// </summary>
        public bool EnableLifecycleTracking { get; set; } = false;

        /// <summary>
        /// Inactivity window after which the next event starts a new session. Null (default)
        /// disables it, as in the Flutter SDK, where sessions end only on lifecycle changes.
        /// </summary>
        public TimeSpan? SessionTimeout { get; set; }

        /// <summary>
        /// Installs the global error handlers at construction
        /// (<see cref="AppDomain.UnhandledException"/> and
        /// <see cref="System.Threading.Tasks.TaskScheduler.UnobservedTaskException"/>).
        /// Opt-in: the default application behaviour is never changed. Equivalent to calling
        /// <see cref="DevAllAnalytics.CaptureUnhandledErrors"/>. Default: false.
        /// </summary>
        public bool CaptureUnhandledErrors { get; set; } = false;

        /// <summary>
        /// Environment stamped on automatic events (crashes, lifecycle, screen metrics).
        /// Default: <see cref="DevAllEnvironment.Prod"/> (same as the Flutter SDK).
        /// </summary>
        public DevAllEnvironment AutoEventsEnvironment { get; set; } = DevAllEnvironment.Prod;

        // ---- Extensibility ---------------------------------------------------------------

        /// <summary>
        /// <c>OnBeforeSend</c> hook, run for every event before it is queued/sent. Return the event
        /// (modified or not) to send it, or <c>null</c> to block it. More hooks can be added with
        /// <see cref="DevAllAnalytics.AddMiddleware"/>.
        /// </summary>
        public DevAllEventMiddleware? OnBeforeSend { get; set; }

        /// <summary>
        /// Additional destinations every event is forwarded to (see <see cref="IDevAllEventDestination"/>).
        /// </summary>
        public IList<IDevAllEventDestination> Destinations { get; } = new List<IDevAllEventDestination>();

        // ---- Debug -----------------------------------------------------------------------

        /// <summary>
        /// Records SDK activity in <see cref="DevAllAnalytics.DebugLog"/>, writes it to
        /// <see cref="System.Diagnostics.Debug"/> and raises <see cref="OnDebugEvent"/>.
        /// Replaces the Flutter debug overlay (the .NET SDK has no UI). Default: false.
        /// </summary>
        public bool Debug { get; set; } = false;

        /// <summary>
        /// Called for every debug entry when <see cref="Debug"/> is true. Handy to bridge to
        /// <c>ILogger</c>: <c>e =&gt; logger.LogDebug("{Type}: {Message}", e.Type, e.Message)</c>.
        /// </summary>
        public Action<DevAllDebugEntry>? OnDebugEvent { get; set; }
    }
}
