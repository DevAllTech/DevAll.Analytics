using System.Net;

namespace DevAll.Analytics.Tests;

/// <summary>
/// Test double for <see cref="HttpMessageHandler"/> that records every request
/// and returns a configurable queue of status codes (defaults to 200 OK).
/// </summary>
public sealed class CapturingHandler : HttpMessageHandler
{
    public sealed record CapturedRequest(
        string Url,
        string? ContentType,
        string Body,
        IReadOnlyDictionary<string, string> Headers);

    public List<CapturedRequest> Requests { get; } = new();
    public Queue<HttpStatusCode> Responses { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);

        var contentType = request.Content?.Headers.ContentType?.ToString();

        var headers = new Dictionary<string, string>();
        foreach (var header in request.Headers)
            headers[header.Key] = string.Join(",", header.Value);

        Requests.Add(new CapturedRequest(request.RequestUri!.ToString(), contentType, body, headers));

        var status = Responses.Count > 0 ? Responses.Dequeue() : HttpStatusCode.OK;
        return new HttpResponseMessage(status) { Content = new StringContent("{}") };
    }
}
