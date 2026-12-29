using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace D365Sync.Tests;

public sealed class FakeHandler : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> _responses = new();

    public List<(HttpMethod Method, string Url, string? Body, string? Auth)> Requests { get; } = [];

    public FakeHandler Respond(HttpStatusCode status, string? json = null, TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage(status);
        if (json is not null)
            response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (retryAfter is not null)
            response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter.Value);
        _responses.Enqueue(response);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method,
                      Uri.UnescapeDataString(request.RequestUri!.ToString()),
                      body,
                      request.Headers.Authorization?.ToString()));
        return _responses.Dequeue();
    }
}