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
    }
}
