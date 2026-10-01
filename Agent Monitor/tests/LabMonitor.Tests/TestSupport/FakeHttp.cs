using System.IO.Compression;

namespace LabMonitor.Tests.TestSupport;

/// <summary>Records requests and replies with a scripted response or exception.</summary>
internal sealed class FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
{
    public List<CapturedRequest> Requests { get; } = [];

    public static FakeHttpHandler Returning(Func<HttpResponseMessage> response) => new((_, _) => Task.FromResult(response()));

    public static FakeHttpHandler Throwing(Exception exception) => new((_, _) => throw exception);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        Requests.Add(new CapturedRequest(request.Method, request.RequestUri!, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
            request.Content?.Headers.ContentEncoding.ToArray() ?? [], body));
        return await responder(request, cancellationToken);
    }
}

internal sealed record CapturedRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string[] ContentEncoding, byte[] Body)
{
    public string DecodedBody()
    {
        if (!ContentEncoding.Contains("gzip"))
        {
            return System.Text.Encoding.UTF8.GetString(Body);
        }

        using var input = new GZipStream(new MemoryStream(Body), CompressionMode.Decompress);
        using var reader = new StreamReader(input);
        return reader.ReadToEnd();
    }
}

internal sealed class FakeHttpClientFactory(HttpMessageHandler handler, TimeSpan? timeout = null) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) =>
        new(handler, disposeHandler: false) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
}
