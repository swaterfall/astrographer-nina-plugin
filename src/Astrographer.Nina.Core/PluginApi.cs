using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Astrographer.Nina.Core;

/// <summary>
/// Astrographer's side of the plugin: <c>/api/app/v1/nina/plugin/</c>.
/// Linking by a code typed into the app, then events and frame previews sent with the install's token.
/// </summary>
public sealed class PluginApi {
    public const string DefaultServer = "https://astrographer.app";
    const string Path = "/api/app/v1/nina/plugin/";

    static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly HttpClient http;
    readonly Uri baseUri;

    public PluginApi(HttpClient http, string? server = null) {
        this.http = http;
        var root = string.IsNullOrWhiteSpace(server) ? DefaultServer : server.Trim().TrimEnd('/');
        baseUri = new Uri(root + Path);
    }

    /// <summary>Starts linking: the code to type into the app, and the secret to poll with.</summary>
    public async Task<LinkStart> StartLink(string name, CancellationToken token) {
        var response = await Send(HttpMethod.Post, "link", new { name }, null, token);
        return await Read<LinkStart>(response, token);
    }

    /// <summary>Pending until someone types the code into the app, then the token, once.</summary>
    public async Task<LinkPoll> PollLink(string pollSecret, CancellationToken token) {
        var response = await Send(HttpMethod.Post, "link/poll", new { poll_secret = pollSecret }, null, token);
        if (response.StatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound) {
            using (response) {
                return new LinkPoll { Status = "expired", Message = (await ReadError(response, token)).Message };
            }
        }
        return await Read<LinkPoll>(response, token);
    }

    /// <summary>Whose account the token belongs to, or null once it has been unlinked in the app.</summary>
    public async Task<Me?> Me(string ninaToken, CancellationToken token) {
        var response = await Send(HttpMethod.Get, "me", null, ninaToken, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized) {
            return null;
        }
        return await Read<Me>(response, token);
    }

    public async Task<EventsResult> SendEvents(IReadOnlyList<NinaEvent> events, string ninaToken, CancellationToken token) {
        var body = new { events = events.Select(e => e.ToWire()).ToList() };
        var response = await Send(HttpMethod.Post, "events", body, ninaToken, token);
        return await Read<EventsResult>(response, token);
    }

    /// <summary>The frame just saved, as a small JPEG. Only after its frame_saved event has been sent.</summary>
    public async Task SendPreview(FramePreview preview, string ninaToken, CancellationToken token) {
        var body = new {
            session = preview.Session,
            at = preview.At.UtcDateTime.ToString("O"),
            target = preview.Target,
            filter = preview.Filter,
            image = Convert.ToBase64String(preview.Jpeg),
        };
        var response = await Send(HttpMethod.Post, "preview", body, ninaToken, token);
        await Read<JsonElement>(response, token);
    }

    async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, string? ninaToken, CancellationToken token) {
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        if (body != null) {
            // with its length, not streamed: a chunked body arrives empty at some servers (Django's own among them)
            request.Content = new StringContent(JsonSerializer.Serialize(body, Json), System.Text.Encoding.UTF8, "application/json");
        }
        if (ninaToken != null) {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ninaToken);
        }
        try {
            return await http.SendAsync(request, token);
        } catch (HttpRequestException e) {
            throw new ApiException(0, "unreachable", "Astrographer can't be reached: " + e.Message);
        } catch (TaskCanceledException) when (!token.IsCancellationRequested) {
            throw new ApiException(0, "timeout", "Astrographer took too long to answer.");
        }
    }

    static async Task<T> Read<T>(HttpResponseMessage response, CancellationToken token) {
        using (response) {
            if (!response.IsSuccessStatusCode) {
                var (code, message) = await ReadError(response, token);
                throw new ApiException((int)response.StatusCode, code, message);
            }
            return (await response.Content.ReadFromJsonAsync<T>(Json, token))!;
        }
    }

    /// <summary>The app API's errors are {"error": "a sentence", "code": "for_code"} (views/base.py).</summary>
    static async Task<(string Code, string Message)> ReadError(HttpResponseMessage response, CancellationToken token) {
        var status = (int)response.StatusCode;
        try {
            var error = await response.Content.ReadFromJsonAsync<ErrorBody>(Json, token);
            if (!string.IsNullOrEmpty(error?.Error)) {
                return (error.Code ?? "http_" + status, error.Error);
            }
        } catch (JsonException) {
        } catch (NotSupportedException) {
        }
        return ("http_" + status, $"Astrographer answered {status}.");
    }

    sealed class ErrorBody {
        public string? Error { get; set; }
        public string? Code { get; set; }
    }
}

public sealed class ApiException(int status, string? code, string message) : Exception(message) {
    public int Status { get; } = status;
    public string? Code { get; } = code;

    /// <summary>Worth trying again later: unreachable, too many requests, or a server error.</summary>
    public bool Transient => Status == 0 || Status == 429 || Status >= 500;
}

public sealed class LinkStart {
    public string Code { get; set; } = "";
    public string PollSecret { get; set; } = "";
    public int ExpiresIn { get; set; }
    public int Interval { get; set; } = 5;
}

public sealed class LinkPoll {
    /// <summary>pending, linked, or expired (the code ran out or was used: start again).</summary>
    public string Status { get; set; } = "";
    public string? Token { get; set; }
    public string? Username { get; set; }
    public string? Message { get; set; }
}

public sealed class Me {
    public string Username { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class EventsResult {
    public int Stored { get; set; }
    public int Duplicates { get; set; }
    public List<JsonElement> Rejected { get; set; } = [];
}

public sealed record FramePreview(string Session, DateTimeOffset At, string? Target, string? Filter, byte[] Jpeg);
