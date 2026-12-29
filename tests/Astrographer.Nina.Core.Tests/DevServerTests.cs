using Astrographer.Nina.Core;
using Xunit;

namespace Astrographer.Nina.Core.Tests;

/// <summary>
/// A short night sent to a real Astrographer server, the way the plugin sends it: only when
/// ASTROGRAPHER_DEV_SERVER (such as http://localhost:9191) and ASTROGRAPHER_DEV_TOKEN (a linked install's
/// nina_ token) are set. A Live Activity on a phone signed in to that account shows it.
/// </summary>
public class DevServerTests {
    [Fact]
    public async Task A_short_night_reaches_the_server() {
        var server = Environment.GetEnvironmentVariable("ASTROGRAPHER_DEV_SERVER");
        var token = Environment.GetEnvironmentVariable("ASTROGRAPHER_DEV_TOKEN");
        if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(token)) {
            return;
        }
        var pause = int.TryParse(Environment.GetEnvironmentVariable("ASTROGRAPHER_DEV_PAUSE"), out var seconds) ? seconds : 0;
        var folder = Path.Combine(Path.GetTempPath(), "astrographer-nina-dev", Guid.NewGuid().ToString("N"));
        var api = new PluginApi(new HttpClient(), server);
        Assert.NotNull(await api.Me(token, default));

        var queue = new EventQueue(Path.Combine(folder, "queue.jsonl"));
        using var sender = new Sender(queue, api, () => token) { SendPreviews = true };
        // a refused batch is let go (so it can't block the night), which would hide it here
        var problems = new List<string>();
        sender.Status += status => {
            if (!status.StartsWith("Sent ")) {
                problems.Add(status);
            }
        };
        var tracker = new SessionTracker(queue.Add);
        var random = new Random(7);

        async Task Flush() {
            while (await sender.SendSome(default)) {
            }
            if (pause > 0) {
                await Task.Delay(TimeSpan.FromSeconds(pause));
            }
        }

        tracker.SequenceStarting("Plugin test rig", ["M45"], DateTimeOffset.UtcNow.AddHours(3));
        tracker.GuidingStarted();
        await Flush();
        for (var i = 1; i <= 6; i++) {
            var saved = tracker.FrameSaved(new Frame {
                ImageType = "LIGHT", Target = "M45", RaDegrees = 56.75, DecDegrees = 24.12, Filter = "L",
                ExposureSeconds = 300, Hfr = Math.Round(2 + random.NextDouble() * 0.3, 2), Stars = 700, RmsArcsec = 0.55,
                Temperature = -10, FramesPlanned = 6, EstimatedEnd = DateTimeOffset.UtcNow.AddHours(3),
            })!;
            sender.Preview(new FramePreview(saved.Session, saved.At, "M45", "L", TinyJpeg), saved.Seq);
            await Flush();
        }
        tracker.SequenceFinished("finished", null);
        await Flush();

        Assert.Equal(0, queue.Count);
        Assert.Empty(problems);
        Directory.Delete(folder, true);
    }

    // a 1x1 grey JPEG
    static readonly byte[] TinyJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wgALCAABAAEBAREA/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxA=");
}
