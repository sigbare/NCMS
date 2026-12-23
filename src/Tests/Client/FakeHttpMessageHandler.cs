using System.Net;
using System.Text;

namespace NCMS.Tests.Client;

internal sealed class FakeHttpMessageHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler = handler;

    public FakeHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        : this((request, _) => handler(request))
    {
    }

    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> RequestBodies { get; } = [];
    public int DisposeCount { get; private set; }

    public string LastRequestBody => RequestBodies[^1];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Requests.Add(request);
        RequestBodies.Add(
            request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken));

        return await _handler(request, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            DisposeCount++;

        base.Dispose(disposing);
    }
}

internal static class FakeResponses
{
    public static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        ReasonPhrase = "OK",
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    public static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK)
    {
        ReasonPhrase = "OK",
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    public static HttpResponseMessage Error(
        HttpStatusCode status,
        string reasonPhrase,
        string body) => new(status)
    {
        ReasonPhrase = reasonPhrase,
        Content = new StringContent(body, Encoding.UTF8, "text/plain"),
    };
}
