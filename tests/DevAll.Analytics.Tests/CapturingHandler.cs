using System.IO.Compression;
using System.Net;
using System.Text;

namespace DevAll.Analytics.Tests;

/// <summary>
/// Test double for <see cref="HttpMessageHandler"/> that records every request
/// and returns a configurable queue of status codes (defaults to 200 OK).
/// Gzip bodies (<c>Content-Encoding: gzip</c>) are decompressed into <see cref="CapturedRequest.Body"/>.
/// </summary>
public sealed class CapturingHandler : HttpMessageHandler
{
    public sealed record CapturedRequest(
        string Url,
        string? ContentType,
        string Body,
        IReadOnlyDictionary<string, string> Headers,
        string? ContentEncoding = null,
        byte[]? RawBody = null);

    private readonly object _gate = new();
    private readonly List<CapturedRequest> _requests = new();

    /// <summary>Snapshot of the requests received so far.</summary>
    public List<CapturedRequest> Requests
    {
        get { lock (_gate) return _requests.ToList(); }
    }

    public Queue<HttpStatusCode> Responses { get; } = new();

    /// <summary>When true every request fails with a network error (simulates being offline).</summary>
    public volatile bool Offline;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        byte[] raw = request.Content is null
            ? Array.Empty<byte>()
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);

        var encoding = request.Content?.Headers.ContentEncoding.FirstOrDefault();
        var bodyBytes = raw;
        if (string.Equals(encoding, "gzip", StringComparison.OrdinalIgnoreCase))
        {
            using var input = new MemoryStream(raw);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            bodyBytes = output.ToArray();
        }

        var contentType = request.Content?.Headers.ContentType?.ToString();

        var headers = new Dictionary<string, string>();
        foreach (var header in request.Headers)
            headers[header.Key] = string.Join(",", header.Value);

        lock (_gate)
        {
            _requests.Add(new CapturedRequest(
                request.RequestUri!.ToString(),
                contentType,
                Encoding.UTF8.GetString(bodyBytes),
                headers,
                encoding,
                raw));
        }

        if (Offline) throw new HttpRequestException("No internet");

        HttpStatusCode status;
        lock (_gate) status = Responses.Count > 0 ? Responses.Dequeue() : HttpStatusCode.OK;
        return new HttpResponseMessage(status) { Content = new StringContent("{}") };
    }
}
