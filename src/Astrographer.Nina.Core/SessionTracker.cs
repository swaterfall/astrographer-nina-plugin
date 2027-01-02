namespace Astrographer.Nina.Core;

/// <summary>
/// What NINA reports through the night, turned into the events Astrographer's server takes. A
/// session is one run of a sequence (the simple sequencer's or the advanced one), from its start to its end.
/// NINA says a sequence is starting before its pre-sequence checklist, which can stop it then and there, so a
/// session begins only once the sequence is really running (<see cref="SequenceRunning"/>, or its first light
/// frame), and a sequence that never ran sends nothing. A light frame saved outside a
/// sequence (by hand, or by anything that doesn't run the sequencer) starts a session of its own, with no plan,
/// which ends once no light frame has come for <see cref="LooseSessionGap"/>; a sequence started meanwhile
/// takes it over, so the shots before it count towards the night. Nothing else is sent outside a session.
///
/// Guiding that stops is only "lost" once it has stayed stopped for <see cref="GuidingGrace"/>, and not
/// while NINA itself has paused it for an autofocus run or a meridian flip, so the night's ordinary pauses
/// don't wake anyone. <see cref="Tick"/> is to be called every few seconds for that.
///
/// A light exposure of <see cref="ShortestShown"/> or more is reported as it starts, for the phone to count
/// down. The next exposure usually starts a moment before the last frame is saved, so it waits for that frame
/// and goes inside its event: one event, so one update of the phone.
/// </summary>
public sealed class SessionTracker {
    public static readonly TimeSpan GuidingGrace = TimeSpan.FromSeconds(90);
    /// <summary>
    /// With nothing else to say for this long (a long exposure, a wait for darkness or a flip), a heartbeat
    /// says NINA is still running and connected, so the server can tell a quiet spell from a computer gone
    /// silent (its "NINA has gone quiet" alert).
    /// </summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(5);
    /// <summary>How long a session started by a frame, not a sequence, waits for another frame before it ends.</summary>
    public static readonly TimeSpan LooseSessionGap = TimeSpan.FromMinutes(30);

    /// <summary>Shorter exposures aren't reported: the phone is updated about once a minute, too seldom to follow them.</summary>
    public static readonly TimeSpan ShortestShown = TimeSpan.FromSeconds(60);
    /// <summary>How long an exposure that has started waits for the frame before it to be saved.</summary>
    public static readonly TimeSpan FrameWait = TimeSpan.FromSeconds(8);

    readonly Action<NinaEvent> emit;
    readonly Func<DateTimeOffset> now;
    readonly object gate = new();

    string? session;
    int seq;
    string? target;
    int targetFrames;
    int frames;
    double integration;
    bool guided;
    DateTimeOffset? guidingStoppedAt;
    bool guidingReported;
    bool focusing;
    bool flipping;
    bool? safe;
    DateTimeOffset lastSent;
    /// <summary>A sequence NINA said was starting, not yet seen running.</summary>
    PendingStart? pending;
    /// <summary>The session was started by a frame, not by a sequence.</summary>
    bool loose;
    DateTimeOffset lastFrameAt;
    /// <summary>The light exposure under way, if it is long enough to show.</summary>
    Exposure? exposure;
    /// <summary>It hasn't been sent yet: it is waiting, since then, for the frame before it.</summary>
    DateTimeOffset? exposureHeldSince;
    /// <summary>An exposure was reported whose frame hasn't been saved yet.</summary>
    bool frameDue;

    public SessionTracker(Action<NinaEvent> emit, Func<DateTimeOffset>? now = null) {
        this.emit = emit;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public bool InSession {
        get { lock (gate) return session != null; }
    }

    public string? Session {
        get { lock (gate) return session; }
    }

    /// <summary>
    /// NINA is about to start a sequence. Nothing is sent yet: its checklist may still stop it. The session
    /// begins at <see cref="SequenceRunning"/>, or at its first light frame.
    /// </summary>
    public void SequenceStarting(string? profile, IEnumerable<string> targets, DateTimeOffset? estimatedEnd) {
        lock (gate) pending = new PendingStart(profile, targets.ToList(), estimatedEnd);
    }

    /// <summary>
    /// The sequence NINA said was starting is running (it got past its checklist), with its end worked out
    /// again now that it has begun.
    /// </summary>
    public void SequenceRunning(DateTimeOffset? estimatedEnd = null) {
        lock (gate) {
            if (pending != null && estimatedEnd != null) {
                pending = pending with { EstimatedEnd = estimatedEnd };
            }
            BeginPending();
        }
    }

    /// <summary>A sequence NINA said was starting and that hasn't been seen running yet.</summary>
    public bool SequencePending {
        get { lock (gate) return pending != null; }
    }

    void BeginPending() {
        if (pending is not PendingStart start) {
            return;
        }
        pending = null;
        if (session != null && loose) {
            // the shots taken by hand were the start of this night: the sequence carries the session on
            loose = false;
        } else {
            if (session != null) {
                End("stopped", null);
            }
            Begin();
        }
        Emit("session_started", new EventData().Add("profile", start.Profile).Add("targets", start.Targets).Add("estimated_end", start.EstimatedEnd));
    }

    void Begin() {
        session = Guid.NewGuid().ToString();
        seq = 0;
        target = null;
        targetFrames = frames = 0;
        integration = 0;
        loose = false;
        guided = guidingReported = focusing = flipping = false;
        guidingStoppedAt = null;
        safe = null;
        exposure = null;
        exposureHeldSince = null;
        frameDue = false;
    }

    /// <summary>
    /// A light exposure has started in the sequence, to end at `ends`. Sent at once, or with the frame before it
    /// if that is still to be saved.
    /// </summary>
    public void ExposureStarted(double seconds, DateTimeOffset ends) {
        lock (gate) {
            if (session == null) {
                return;
            }
            exposureHeldSince = null;
            if (!(seconds >= ShortestShown.TotalSeconds)) {
                exposure = null;
                return;
            }
            exposure = new Exposure(seconds, ends);
            if (frameDue) {
                exposureHeldSince = now();
            } else {
                SendExposure();
            }
        }
    }

    void SendExposure() {
        exposureHeldSince = null;
        if (Exposing() is Exposure current) {
            frameDue = true;
            Emit("exposure_started", new EventData().Add("exposing", current.Seconds).Add("exposing_until", current.Ends));
        }
    }

    Exposure? Exposing() => exposure is Exposure current && current.Ends > now() ? current : null;

    /// <summary>
    /// A frame saved. Returns its frame_saved event (for its preview), or null for anything but a light frame.
    /// A light frame outside a session starts one.
    /// </summary>
    public NinaEvent? FrameSaved(Frame frame) {
        lock (gate) {
            if (!frame.IsLight) {
                return null;
            }
            BeginPending();
            if (session == null) {
                Begin();
                loose = true;
                Emit("session_started", new EventData().Add("profile", frame.Profile));
            }
            lastFrameAt = now();
            FocusRunUnfinished();
            var name = string.IsNullOrWhiteSpace(frame.Target) ? null : frame.Target.Trim();
            if (name != null && name != target) {
                target = name;
                targetFrames = 0;
                Emit("target_started", new EventData()
                    .Add("target", name)
                    .Add("ra", frame.RaDegrees, 5)
                    .Add("dec", frame.DecDegrees, 5)
                    .Add("frames_planned", frame.FramesPlanned)
                    .Add("estimated_end", frame.EstimatedEnd));
            }
            targetFrames++;
            frames++;
            if (double.IsFinite(frame.ExposureSeconds) && frame.ExposureSeconds > 0) {
                integration += frame.ExposureSeconds;
            }
            // the exposure after this frame, if it has already started
            var next = Exposing();
            exposureHeldSince = null;
            frameDue = next != null;
            return Emit("frame_saved", new EventData()
                .Add("target", target)
                .Add("filter", frame.Filter)
                .Add("exposure", frame.ExposureSeconds)
                .Add("index", targetFrames)
                .Add("total", frame.FramesPlanned)
                .Add("hfr", frame.Hfr is > 0 ? frame.Hfr : null)
                .Add("stars", frame.Stars is > 0 ? frame.Stars : null)
                .Add("rms", frame.RmsArcsec is > 0 ? frame.RmsArcsec : null)
                .Add("temperature", frame.Temperature, 1)
                .Add("exposing", next?.Seconds)
                .Add("exposing_until", next?.Ends));
        }
    }

    public void AutofocusStarting() {
        lock (gate) {
            FocusRunUnfinished();
            focusing = true;
        }
    }

    /// <summary>
    /// NINA tells plugins only of autofocus runs that succeed. So a run that started and never said so has failed,
    /// once the night moves on without it: a frame saved, another run started, or the sequence over.
    /// </summary>
    void FocusRunUnfinished() {
        if (!focusing) {
            return;
        }
        focusing = false;
        if (session != null) {
            Emit("autofocus", new EventData().Add("success", false));
        }
    }

    public void AutofocusFinished(bool success, double? position, string? filter) {
        lock (gate) {
            focusing = false;
            if (session != null) {
                Emit("autofocus", new EventData().Add("success", success).Add("position", position, 0).Add("filter", filter));
            }
        }
    }

    public void MeridianFlipStarting() {
        lock (gate) flipping = true;
    }

    public void MeridianFlipFinished(bool success) {
        lock (gate) {
            flipping = false;
            if (session != null) {
                Emit("meridian_flip", new EventData().Add("success", success));
            }
        }
    }

    public void GuidingStarted() {
        lock (gate) {
            guided = true;
            guidingStoppedAt = null;
            if (guidingReported) {
                guidingReported = false;
                if (session != null) {
                    Emit("guiding_resumed", new EventData());
                }
            }
        }
    }

    public void GuidingStopped() {
        lock (gate) {
            if (guided && guidingStoppedAt == null) {
                guidingStoppedAt = now();
            }
        }
    }

    public void SafetyChanged(bool isSafe) {
        lock (gate) {
            if (safe == isSafe) {
                return;
            }
            var was = safe;
            safe = isSafe;
            if (session == null) {
                return;
            }
            if (!isSafe) {
                Emit("safety_unsafe", new EventData().Add("source", "safety monitor"));
            } else if (was == false) {
                Emit("safety_safe", new EventData());
            }
        }
    }

    /// <summary>
    /// Every few seconds: guiding that has stayed stopped long enough is reported lost, and a heartbeat goes
    /// when nothing else has for a while.
    /// </summary>
    public void Tick() {
        lock (gate) {
            if (session == null) {
                return;
            }
            if (loose && now() - lastFrameAt >= LooseSessionGap) {
                End("finished", null);
                return;
            }
            CheckGuiding();
            if (exposureHeldSince is DateTimeOffset held && now() - held >= FrameWait) {
                SendExposure();
            }
            if (now() - lastSent >= Heartbeat) {
                Emit("heartbeat", new EventData());
            }
        }
    }

    void CheckGuiding() {
        if (guidingReported || guidingStoppedAt is not DateTimeOffset stopped) {
            return;
        }
        if (focusing || flipping) {
            // NINA pauses guiding for these itself; the grace starts again after
            guidingStoppedAt = now();
            return;
        }
        var stoppedFor = now() - stopped;
        if (stoppedFor >= GuidingGrace) {
            guidingReported = true;
            Emit("guiding_lost", new EventData().Add("seconds", (int)stoppedFor.TotalSeconds));
        }
    }

    /// <summary>The sequence ended: finished, stopped (cancelled), or error, with what went wrong.</summary>
    public void SequenceFinished(string reason, string? error) {
        lock (gate) {
            if (pending != null) {
                // it never got going (cancelled at NINA's checklist, say): nothing to tell
                pending = null;
                return;
            }
            if (session != null) {
                End(reason, error);
            }
        }
    }

    void End(string reason, string? error) {
        FocusRunUnfinished();
        if (reason == "error") {
            Emit("sequence_error", new EventData().Add("message", error ?? "The sequence stopped with an error."));
        }
        Emit("session_ended", new EventData()
            .Add("reason", reason)
            .Add("frames", frames)
            .Add("integration_seconds", integration, 0));
        session = null;
        loose = false;
    }

    NinaEvent Emit(string type, EventData data) {
        lastSent = now();
        var e = new NinaEvent(session!, seq++, type, lastSent, data.ToJson());
        emit(e);
        return e;
    }
}

/// <summary>A light exposure under way: how long it is, and when it ends.</summary>
sealed record Exposure(double Seconds, DateTimeOffset Ends);

sealed record PendingStart(string? Profile, List<string> Targets, DateTimeOffset? EstimatedEnd);

/// <summary>A saved frame, as NINA describes it.</summary>
public sealed record Frame {
    public string? ImageType { get; init; }
    public string? Target { get; init; }
    /// <summary>NINA's active profile, for a session this frame starts.</summary>
    public string? Profile { get; init; }
    public double? RaDegrees { get; init; }
    public double? DecDegrees { get; init; }
    public string? Filter { get; init; }
    public double ExposureSeconds { get; init; } = double.NaN;
    public double? Hfr { get; init; }
    public int? Stars { get; init; }
    public double? RmsArcsec { get; init; }
    public double? Temperature { get; init; }
    /// <summary>The frames the sequence plans for this target, when it can be worked out.</summary>
    public int? FramesPlanned { get; init; }
    public DateTimeOffset? EstimatedEnd { get; init; }

    /// <summary>Only light frames make a session's progress; NINA also saves flats, darks and snapshots.</summary>
    public bool IsLight => string.IsNullOrEmpty(ImageType) || ImageType.Equals("LIGHT", StringComparison.OrdinalIgnoreCase);
}
