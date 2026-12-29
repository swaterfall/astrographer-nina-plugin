using System.Net;
using System.Text.Json.Nodes;
using Astrographer.Nina.Core;
using Xunit;

namespace Astrographer.Nina.Core.Tests;

public class SendingTests : IDisposable {
    readonly string folder = Path.Combine(Path.GetTempPath(), "astrographer-nina-tests", Guid.NewGuid().ToString("N"));
    readonly FakeServer server = new();
    string? token = "nina_secret";

    string QueuePath => Path.Combine(folder, "queue.jsonl");

    static NinaEvent Event(int seq, string type = "frame_saved", string session = "s1") =>
        new(session, seq, type, DateTimeOffset.UtcNow, new JsonObject { ["hfr"] = 2.1 });

    Sender NewSender(EventQueue queue) => new(queue, new PluginApi(server.Client(), "http://dev.test"), () => token);

    [Fact]
    public void The_queue_survives_NINA_closing() {
        var queue = new EventQueue(QueuePath);
        queue.Add(Event(0, "session_started"));
        queue.Add(Event(1));
        queue.Remove([queue.Peek(1)[0]]);

        var reopened = new EventQueue(QueuePath);
        Assert.Equal(1, reopened.Count);
        var only = reopened.Peek(10).Single();
        Assert.Equal((1, "frame_saved", 2.1), (only.Seq, only.Type, (double?)only.Data["hfr"]));
    }

    [Fact]
    public async Task Events_go_in_batches_with_the_token_and_leave_the_queue() {
        var queue = new EventQueue(QueuePath);
        for (var i = 0; i < 150; i++) {
            queue.Add(Event(i));
        }
        using var sender = NewSender(queue);
        server.Answer = (_, body) => (HttpStatusCode.OK, $$"""{"stored": {{body!["events"]!.AsArray().Count}}, "duplicates": 0, "rejected": []}""");

        Assert.True(await sender.SendSome(default));
        Assert.True(await sender.SendSome(default));
        Assert.False(await sender.SendSome(default));

        Assert.Equal(0, queue.Count);
        Assert.Equal([100, 50], server.Requests.Select(r => r.Body!["events"]!.AsArray().Count));
        Assert.All(server.Requests, r => Assert.Equal(("events", "nina_secret"), (r.Path, r.Auth)));
        var first = server.Requests[0].Body!["events"]![0]!;
        Assert.Equal("s1", (string?)first["session"]);
        Assert.EndsWith("Z", (string?)first["at"]);
    }

    [Fact]
    public async Task Nothing_is_lost_while_the_server_is_unreachable() {
        var queue = new EventQueue(QueuePath);
        queue.Add(Event(0));
        using var sender = NewSender(queue);
        server.Answer = (_, _) => (HttpStatusCode.BadGateway, "<html>");

        var error = await Assert.ThrowsAsync<ApiException>(() => sender.SendSome(default));
        Assert.True(error.Transient);
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public async Task Unlinked_in_the_app_stops_the_sending() {
        var queue = new EventQueue(QueuePath);
        queue.Add(Event(0));
        using var sender = NewSender(queue);
        var unlinked = false;
        sender.Unlinked += () => unlinked = true;
        server.Answer = (_, _) => (HttpStatusCode.Unauthorized, """{"error": "This NINA install isn't linked to Astrographer.", "code": "not_linked"}""");

        Assert.False(await sender.SendSome(default));
        Assert.True(unlinked);
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public async Task A_batch_the_server_refuses_for_good_does_not_block_the_rest() {
        var queue = new EventQueue(QueuePath);
        queue.Add(Event(0));
        using var sender = NewSender(queue);
        server.Answer = (_, _) => (HttpStatusCode.BadRequest, """{"error": "Send a list of events.", "code": "invalid_request"}""");

        Assert.True(await sender.SendSome(default));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public async Task A_preview_follows_its_frame_and_only_the_newest_goes() {
        var queue = new EventQueue(QueuePath);
        using var sender = NewSender(queue);
        sender.SendPreviews = true;
        queue.Add(Event(4));
        sender.Preview(new FramePreview("s1", DateTimeOffset.UtcNow, "M31", "L", [0xFF, 0xD8, 0xFF, 1]), 4);
        sender.Preview(new FramePreview("s1", DateTimeOffset.UtcNow, "M31", "L", [0xFF, 0xD8, 0xFF, 2]), 4);

        while (await sender.SendSome(default)) {
        }

        Assert.Equal(["events", "preview"], server.Requests.Select(r => r.Path));
        var preview = server.Requests[1].Body!;
        Assert.Equal(Convert.ToBase64String([0xFF, 0xD8, 0xFF, 2]), (string?)preview["image"]);
        Assert.Equal(("M31", "L", "s1"), ((string?)preview["target"], (string?)preview["filter"], (string?)preview["session"]));
    }

    static FramePreview AnyPreview => new("s1", DateTimeOffset.UtcNow, "M31", "L", [0xFF, 0xD8, 0xFF]);

    [Fact]
    public async Task Unlinking_drops_the_waiting_preview_so_the_next_account_never_gets_it() {
        var queue = new EventQueue(QueuePath);
        using var sender = NewSender(queue);
        sender.SendPreviews = true;
        sender.Preview(AnyPreview, 0);

        token = null;
        sender.ClearPreview();
        // a frame that was still being shrunk when the link went
        sender.Preview(AnyPreview, 1);

        token = "nina_another_account";
        Assert.False(await sender.SendSome(default));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Switching_previews_off_drops_the_one_waiting() {
        var queue = new EventQueue(QueuePath);
        using var sender = NewSender(queue);
        sender.SendPreviews = true;
        sender.Preview(AnyPreview, 0);
        sender.SendPreviews = false;

        Assert.False(await sender.SendSome(default));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task No_previews_unless_switched_on_and_nothing_at_all_without_a_token() {
        var queue = new EventQueue(QueuePath);
        using var sender = NewSender(queue);
        Assert.False(sender.SendPreviews);
        sender.Preview(new FramePreview("s1", DateTimeOffset.UtcNow, null, null, [0xFF, 0xD8, 0xFF]), 0);
        Assert.False(await sender.SendSome(default));

        token = null;
        queue.Add(Event(0));
        Assert.False(await sender.SendSome(default));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Linking_waits_for_the_code_to_be_typed_in() {
        var polls = 0;
        server.Answer = (path, _) => path switch {
            "link" => (HttpStatusCode.Created, """{"code": "QCC-K28", "poll_secret": "p", "expires_in": 600, "interval": 5}"""),
            "link/poll" when ++polls < 3 => (HttpStatusCode.OK, """{"status": "pending"}"""),
            "link/poll" => (HttpStatusCode.OK, """{"status": "linked", "token": "nina_abc", "username": "steven"}"""),
            _ => (HttpStatusCode.NotFound, "{}"),
        };
        var shown = "";
        var linker = new Linker(new PluginApi(server.Client(), "http://dev.test"), (_, _) => Task.CompletedTask);

        var linked = await linker.Link("Observatory PC", (code, _) => shown = code, default);

        Assert.Equal("QCC-K28", shown);
        Assert.Equal(new Linked("nina_abc", "steven"), linked);
        Assert.Equal("Observatory PC", (string?)server.Requests[0].Body!["name"]);
        Assert.Equal("p", (string?)server.Requests[1].Body!["poll_secret"]);
    }

    [Fact]
    public async Task A_code_that_runs_out_ends_the_linking() {
        server.Answer = (path, _) => path == "link"
            ? (HttpStatusCode.Created, """{"code": "ABC-DEF", "poll_secret": "p", "expires_in": 600, "interval": 5}""")
            : (HttpStatusCode.Gone, """{"error": "The code expired. Start again.", "code": "expired"}""");
        var linker = new Linker(new PluginApi(server.Client(), "http://dev.test"), (_, _) => Task.CompletedTask);

        Assert.Null(await linker.Link("PC", (_, _) => { }, default));
    }

    public void Dispose() {
        if (Directory.Exists(folder)) {
            Directory.Delete(folder, true);
        }
    }
}
