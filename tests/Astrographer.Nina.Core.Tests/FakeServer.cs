using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Astrographer.Nina.Core.Tests;

/// <summary>Answers the plugin's requests as the test says, and keeps what was sent.</summary>
sealed class FakeServer : HttpMessageHandler {
    public readonly List<(string Path, string? Auth, JsonNode? Body)> Requests = [];
    public Func<string, JsonNode?, (HttpStatusCode, string)> Answer = (_, _) => (HttpStatusCode.OK, "{}");

    public HttpClient Client() => new(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        var path = request.RequestUri!.AbsolutePath.Replace("/api/app/v1/nina/plugin/", "");
        // as a real server needs it: a body with its length (a chunked one arrives empty at Django)
        if (request.Content != null && request.Content.Headers.ContentLength == null) {
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error": "No length."}""") };
        }
        var body = request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(token));
        Requests.Add((path, request.Headers.Authorization?.Parameter, body));
        var (status, json) = Answer(path, body);
        return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
