using Astrographer.Nina.Core;
using Xunit;

namespace Astrographer.Nina.Core.Tests;

public class SessionTrackerTests {
    readonly List<NinaEvent> sent = [];
    DateTimeOffset clock = new(2026, 12, 18, 21, 0, 0, TimeSpan.Zero);
    readonly SessionTracker tracker;

    public SessionTrackerTests() {
        tracker = new SessionTracker(sent.Add, () => clock);
    }

    static Frame Light(string target, string filter = "L", double hfr = 2.1) =>
        new() { ImageType = "LIGHT", Target = target, Filter = filter, ExposureSeconds = 300, Hfr = hfr, Stars = 640, RmsArcsec = 0.62, FramesPlanned = 40 };

    // NINA saying a sequence is starting, then it getting past its checklist
    void Start(string? profile, IEnumerable<string> targets, DateTimeOffset? estimatedEnd) {
        tracker.SequenceStarting(profile, targets, estimatedEnd);
        tracker.SequenceRunning();
    }

    // what happened, without the heartbeats that say nothing has
    List<string> Types() => sent.Select(e => e.Type).Where(type => type != "heartbeat").ToList();

    int Heartbeats() => sent.Count(e => e.Type == "heartbeat");

    [Fact]
    public void A_night_becomes_numbered_events_of_one_session() {
        Start("Esprit 100", ["M31", "NGC 7000"], clock.AddHours(6));
        tracker.FrameSaved(Light("M31"));
        tracker.FrameSaved(Light("M31"));
        tracker.FrameSaved(Light("NGC 7000", "Ha"));
        tracker.SequenceFinished("finished", null);

        Assert.Equal(["session_started", "target_started", "frame_saved", "frame_saved", "target_started", "frame_saved", "session_ended"], Types());
        Assert.Equal(Enumerable.Range(0, 7), sent.Select(e => e.Seq));
        Assert.Single(sent.Select(e => e.Session).Distinct());
        Assert.Equal("Esprit 100", (string?)sent[0].Data["profile"]);

        var second = sent[3].Data;
        Assert.Equal(2, (int?)second["index"]);
        Assert.Equal(40, (int?)second["total"]);
        Assert.Equal(0.62, (double?)second["rms"]);
        // the count starts again for each target
        Assert.Equal(1, (int?)sent[5].Data["index"]);

        var ended = sent[6].Data;
        Assert.Equal("finished", (string?)ended["reason"]);
        Assert.Equal(3, (int?)ended["frames"]);
        Assert.Equal(900, (double?)ended["integration_seconds"]);
        Assert.False(tracker.InSession);
    }

    [Fact]
    public void An_exposure_is_sent_as_it_starts_and_the_next_one_inside_the_frame_before_it() {
        Start(null, ["M31"], null);
        var firstEnds = clock.AddSeconds(300);
        tracker.ExposureStarted(300, firstEnds);
        Assert.Equal(["session_started", "exposure_started"], Types());
        Assert.Equal((300, firstEnds), ((double?)sent[1].Data["exposing"], DateTimeOffset.Parse((string)sent[1].Data["exposing_until"]!)));

        // the next starts while the first is still being saved
        clock = firstEnds.AddSeconds(3);
        tracker.ExposureStarted(300, clock.AddSeconds(300));
        Assert.Equal(2, sent.Count);
        clock += TimeSpan.FromSeconds(4);
        var saved = tracker.FrameSaved(Light("M31"))!;
        Assert.Equal(["session_started", "exposure_started", "target_started", "frame_saved"], Types());
        Assert.Equal(clock.AddSeconds(296), DateTimeOffset.Parse((string)saved.Data["exposing_until"]!));
        clock += TimeSpan.FromSeconds(20);
        tracker.Tick();
        Assert.Equal(4, sent.Count);

        // a frame saved before the next exposure (a dither between) says nothing of one
        clock += TimeSpan.FromSeconds(280);
        Assert.False(tracker.FrameSaved(Light("M31"))!.Data.ContainsKey("exposing_until"));
        tracker.ExposureStarted(300, clock.AddSeconds(300));
        Assert.Equal("exposure_started", Types().Last());
    }

    [Fact]
    public void An_exposure_waits_only_so_long_for_the_frame_before_it_and_that_frame_still_carries_it() {
        Start(null, ["M31"], null);
        tracker.ExposureStarted(120, clock.AddSeconds(120));
        clock += TimeSpan.FromSeconds(122);
        var ends = clock.AddSeconds(120);
        tracker.ExposureStarted(120, ends);
        clock += SessionTracker.FrameWait;
        tracker.Tick();
        Assert.Equal(["session_started", "exposure_started", "exposure_started"], Types());

        // saved late: the exposure still under way isn't wiped off the phone
        clock += TimeSpan.FromSeconds(5);
        Assert.Equal(ends, DateTimeOffset.Parse((string)tracker.FrameSaved(Light("M31"))!.Data["exposing_until"]!));
    }

    [Fact]
    public void Short_exposures_and_any_outside_a_session_are_not_sent() {
        tracker.ExposureStarted(300, clock.AddSeconds(300));
        Assert.Empty(sent);
        Start(null, ["M31"], null);
        tracker.ExposureStarted(29, clock.AddSeconds(29));
        tracker.ExposureStarted(double.NaN, clock.AddSeconds(59));
        Assert.Equal(["session_started"], Types());
        Assert.False(tracker.FrameSaved(Light("M31"))!.Data.ContainsKey("exposing"));
        tracker.ExposureStarted(30, clock.AddSeconds(30));
        Assert.Equal("exposure_started", Types().Last());
    }

    [Fact]
    public void Nothing_is_sent_outside_a_session_or_for_frames_that_are_not_lights() {
        tracker.SafetyChanged(false);
        tracker.AutofocusFinished(true, 10234, "L");
        Assert.Null(tracker.FrameSaved(Light("M31") with { ImageType = "SNAPSHOT" }));
        Assert.Empty(sent);
        Start(null, [], null);
        Assert.Null(tracker.FrameSaved(Light("M31") with { ImageType = "FLAT" }));
        Assert.Equal(["session_started"], Types());
    }

    [Fact]
    public void A_light_frame_outside_a_sequence_starts_a_session_that_ends_after_half_an_hour_without_one() {
        Assert.NotNull(tracker.FrameSaved(Light("M31") with { Profile = "Esprit 100", FramesPlanned = null }));
        Assert.True(tracker.InSession);
        Assert.Equal("Esprit 100", (string?)sent[0].Data["profile"]);
        Assert.False(sent[0].Data.ContainsKey("targets"));

        clock += TimeSpan.FromMinutes(20);
        tracker.FrameSaved(Light("M31"));
        clock += TimeSpan.FromMinutes(29);
        tracker.Tick();
        Assert.True(tracker.InSession);
        clock += TimeSpan.FromMinutes(1);
        tracker.Tick();

        Assert.Equal(["session_started", "target_started", "frame_saved", "frame_saved", "session_ended"], Types());
        Assert.Single(sent.Select(e => e.Session).Distinct());
        Assert.Equal("finished", (string?)sent.Last().Data["reason"]);
        Assert.Equal(2, (int?)sent.Last().Data["frames"]);
        Assert.False(tracker.InSession);
    }

    [Fact]
    public void A_sequence_started_after_shots_by_hand_carries_their_session_on() {
        tracker.FrameSaved(Light("M31"));
        clock += TimeSpan.FromMinutes(5);
        Start("Esprit 100", ["M31"], clock.AddHours(6));
        tracker.FrameSaved(Light("M31"));
        // a sequence session is not ended by a gap
        clock += TimeSpan.FromHours(1);
        tracker.Tick();
        tracker.SequenceFinished("finished", null);

        Assert.Equal(["session_started", "target_started", "frame_saved", "session_started", "frame_saved", "session_ended"], Types());
        Assert.Single(sent.Select(e => e.Session).Distinct());
        Assert.Equal(["M31"], sent[3].Data["targets"]!.AsArray().Select(t => (string?)t));
        Assert.Equal(2, (int?)sent.Last().Data["frames"]);
    }

    [Fact]
    public void Unknown_numbers_are_left_out() {
        Start(null, [], null);
        tracker.FrameSaved(new Frame { Target = "M42", ExposureSeconds = double.NaN, Hfr = double.NaN, Stars = 0 });
        var frame = sent.Last().Data;
        Assert.False(frame.ContainsKey("hfr"));
        Assert.False(frame.ContainsKey("exposure"));
        Assert.False(frame.ContainsKey("stars"));
        Assert.False(frame.ContainsKey("filter"));
    }

    [Fact]
    public void Guiding_is_lost_only_after_the_grace_and_not_while_NINA_paused_it() {
        Start(null, [], null);
        tracker.GuidingStarted();

        // an autofocus run pauses guiding for minutes: that is no loss
        tracker.AutofocusStarting();
        tracker.GuidingStopped();
        clock += TimeSpan.FromMinutes(4);
        tracker.Tick();
        tracker.AutofocusFinished(true, 10234, "L");
        tracker.GuidingStarted();
        Assert.Equal(["session_started", "autofocus"], Types());

        // a stop that lasts is
        tracker.GuidingStopped();
        clock += TimeSpan.FromSeconds(60);
        tracker.Tick();
        Assert.DoesNotContain("guiding_lost", Types());
        clock += TimeSpan.FromSeconds(40);
        tracker.Tick();
        tracker.Tick();
        Assert.Single(sent, e => e.Type == "guiding_lost");
        Assert.Equal(100, (int?)sent.Last().Data["seconds"]);

        tracker.GuidingStarted();
        Assert.Equal("guiding_resumed", sent.Last().Type);
    }

    [Fact]
    public void A_rig_without_a_guider_never_loses_guiding() {
        Start(null, [], null);
        tracker.GuidingStopped();
        clock += TimeSpan.FromMinutes(10);
        tracker.Tick();
        Assert.Equal(["session_started"], Types());
    }

    [Fact]
    public void Safety_is_sent_when_it_changes() {
        Start(null, [], null);
        tracker.SafetyChanged(true);
        tracker.SafetyChanged(false);
        tracker.SafetyChanged(false);
        tracker.SafetyChanged(true);
        Assert.Equal(["session_started", "safety_unsafe", "safety_safe"], Types());
    }

    [Fact]
    public void An_error_says_what_went_wrong_and_a_new_sequence_ends_one_left_running() {
        Start(null, [], null);
        var first = tracker.Session;
        Start(null, [], null);
        Assert.Equal("stopped", (string?)sent.Single(e => e.Type == "session_ended" && e.Session == first).Data["reason"]);
        Assert.NotEqual(first, tracker.Session);

        tracker.SequenceFinished("error", "The mount didn't respond");
        Assert.Equal(["sequence_error", "session_ended"], sent.TakeLast(2).Select(e => e.Type));
        Assert.Equal("The mount didn't respond", (string?)sent[^2].Data["message"]);
        // numbered within each session
        Assert.Equal([0, 1, 2], sent.Where(e => e.Session != first).Select(e => e.Seq));
    }

    [Fact]
    public void A_meridian_flip_pauses_the_guiding_clock_too() {
        Start(null, [], null);
        tracker.GuidingStarted();
        tracker.MeridianFlipStarting();
        tracker.GuidingStopped();
        clock += TimeSpan.FromMinutes(5);
        tracker.Tick();
        tracker.MeridianFlipFinished(true);
        clock += TimeSpan.FromSeconds(30);
        tracker.Tick();
        tracker.GuidingStarted();
        Assert.Equal(["session_started", "meridian_flip"], Types());
    }

    [Fact]
    public void An_autofocus_run_that_never_succeeded_is_reported_failed_once_the_night_moves_on() {
        Start(null, [], null);
        tracker.AutofocusStarting();
        tracker.AutofocusFinished(true, 10400, "L");
        // this one fails: NINA says nothing, and the next frame comes
        tracker.AutofocusStarting();
        tracker.FrameSaved(Light("M31"));
        tracker.AutofocusStarting();
        tracker.SequenceFinished("stopped", null);

        Assert.Equal(["session_started", "autofocus", "autofocus", "target_started", "frame_saved", "autofocus", "session_ended"], Types());
        Assert.Equal([true, false, false], sent.Where(e => e.Type == "autofocus").Select(e => (bool?)e.Data["success"]));
    }

    [Fact]
    public void A_quiet_spell_sends_a_heartbeat_every_five_minutes() {
        Start("Esprit 100", ["M31"], null);
        tracker.FrameSaved(Light("M31"));
        // a 20 minute exposure: ticks every few seconds, a heartbeat each time 5 minutes pass without a word
        for (var i = 0; i < 20 * 12; i++) {
            clock = clock.AddSeconds(5);
            tracker.Tick();
        }
        Assert.Equal(4, Heartbeats());
        tracker.FrameSaved(Light("M31"));
        clock = clock.AddMinutes(4);
        tracker.Tick();
        // the frame said enough
        Assert.Equal(4, Heartbeats());
        tracker.SequenceFinished("finished", null);
        clock = clock.AddMinutes(10);
        tracker.Tick();
        // and nothing once the night has ended
        Assert.Equal("session_ended", sent.Last().Type);
    }

    [Fact]
    public void A_sequence_stopped_at_NINAs_checklist_sends_nothing() {
        tracker.SequenceStarting("Default", [], null);
        Assert.True(tracker.SequencePending);
        Assert.False(tracker.InSession);
        clock = clock.AddSeconds(30);
        tracker.Tick();
        tracker.SequenceFinished("finished", null);

        Assert.Empty(sent);
        Assert.False(tracker.SequencePending);
    }

    [Fact]
    public void A_sequence_begins_once_running_with_its_end_worked_out_again() {
        tracker.SequenceStarting("Default", ["M42"], null);
        Assert.Empty(sent);
        tracker.SequenceRunning(clock.AddMinutes(45));
        tracker.SequenceRunning();

        Assert.Equal(["session_started"], Types());
        Assert.Equal("M42", (string?)sent[0].Data["targets"]![0]);
        Assert.NotNull(sent[0].Data["estimated_end"]);
    }

    [Fact]
    public void A_sequence_not_yet_seen_running_begins_at_its_first_light_frame() {
        tracker.SequenceStarting("Default", ["M42"], null);
        tracker.FrameSaved(Light("M42"));
        tracker.SequenceFinished("finished", null);

        Assert.Equal(["session_started", "target_started", "frame_saved", "session_ended"], Types());
        Assert.Equal("Default", (string?)sent[0].Data["profile"]);
        Assert.Equal(1, (int?)sent[3].Data["frames"]);
    }

    [Fact]
    public void A_sequence_cancelled_at_its_checklist_leaves_the_shots_by_hand_going() {
        tracker.FrameSaved(Light("M42"));
        var session = tracker.Session;
        tracker.SequenceStarting("Default", ["M42"], null);
        tracker.SequenceFinished("finished", null);
        tracker.FrameSaved(Light("M42"));

        Assert.Equal(session, tracker.Session);
        Assert.Equal(["session_started", "target_started", "frame_saved", "frame_saved"], Types());
    }
}
