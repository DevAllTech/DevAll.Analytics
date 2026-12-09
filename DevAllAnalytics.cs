using System.Net.Http.Headers;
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
    /// optional batching and automatic retry with exponential backoff.
    /// </summary>
    public class DevAllAnalytics : IAsyncDisposable, IDisposable
    {
        private const string DefaultBaseUrl = "https://api-analytics.devalltech.dev/api/v1";
        private const int MaxMessageLength = 500;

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
        private bool _disposed;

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
            _batchSize = Math.Max(1, options.BatchSize);

            if (_batchEnabled && options.FlushInterval > TimeSpan.Zero)
            {
                _flushTimer = new Timer(
                    _ => _ = FlushAsync(),
                    null,
                    options.FlushInterval,
                    options.FlushInterval);
            }
        }

        /// <summary>
        /// Tracks an analytics event. When batching is enabled the event is queued
        /// and sent with the next flush; otherwise it is sent immediately.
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
            var body = new Dictionary<string, object?>
            {
                ["deviceId"] = DevAllDeviceIdentity.GetOrCreateDeviceId(),
                ["timestamp"] = (timestamp ?? DateTime.UtcNow).ToUniversalTime().ToString("o"),
                ["type"] = type.ToString().ToLowerInvariant(),
                ["environment"] = environment.ToString().ToLowerInvariant(),
                ["category"] = category,
                ["message"] = Truncate(message, MaxMessageLength),
                ["payload"] = payload,
                ["deviceInfo"] = deviceInfo ?? DevAllSystemInfo.GetDefaultDeviceInfo(),
            };

            // Omit ip entirely when not provided (never send a fake/placeholder ip).
            if (ip != null) body["ip"] = ip;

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

                if (toFlush != null) await SendEventsAsync(toFlush);
            }
            else
            {
                await SendEventsAsync(new List<Dictionary<string, object?>> { body });
            }
        }

        /// <summary>
        /// Sends all currently queued events immediately. No-op when the queue is empty.
        /// </summary>
        public async Task FlushAsync()
        {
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

        /// <summary>
        /// Sends one or more events, choosing the single or batch endpoint, with
        /// retry and exponential backoff on transient (5xx / network) failures.
        /// Failures are swallowed so analytics never breaks the host application.
        /// </summary>
        private async Task SendEventsAsync(List<Dictionary<string, object?>> events)
        {
            if (events.Count == 0) return;

            var isBatch = events.Count > 1;
            var url = isBatch ? $"{_baseUrl}/events/batch" : $"{_baseUrl}/events";
            var json = isBatch
                ? JsonSerializer.Serialize(new { events }, JsonOptions)
                : JsonSerializer.Serialize(events[0], JsonOptions);

            var bytes = Encoding.UTF8.GetBytes(json);

            for (var attempt = 0; attempt <= _maxRetries; attempt++)
            {
                try
                {
                    using var content = new ByteArrayContent(bytes);
                    // Explicit "application/json" WITHOUT a charset parameter. Some
                    // servers reject "application/json; charset=utf-8" during body
                    // validation, which is what StringContent(...) would produce.
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

                    using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
                    request.Headers.TryAddWithoutValidation("x-project-token", _projectToken);

                    using var response = await _httpClient.SendAsync(request).ConfigureAwait(false);
                    var status = (int)response.StatusCode;

                    if (status < 400) return; // success

                    if (status >= 500 && attempt < _maxRetries)
                    {
                        await Task.Delay(BackoffDelay(attempt)).ConfigureAwait(false);
                        continue;
                    }

                    // 4xx: bad data - retrying won't help.
                    return;
                }
                catch (Exception) when (attempt < _maxRetries)
                {
                    await Task.Delay(BackoffDelay(attempt)).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Final network failure: give up silently.
                    return;
                }
            }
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

        /// <summary>
        /// Flushes pending events and disposes owned resources.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            _flushTimer?.Dispose();
            await FlushAsync().ConfigureAwait(false);
            if (_ownsHttpClient) _httpClient.Dispose();

            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Synchronous dispose. Prefer <see cref="DisposeAsync"/> when possible.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _flushTimer?.Dispose();
            try { FlushAsync().GetAwaiter().GetResult(); } catch { /* best effort */ }
            if (_ownsHttpClient) _httpClient.Dispose();

            GC.SuppressFinalize(this);
        }
    }
}
