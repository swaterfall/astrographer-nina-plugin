using System.ComponentModel.Composition;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Astrographer.Nina.Core;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Equipment.Equipment.MyCamera;
using NINA.Equipment.Equipment.MyFocuser;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Model;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.Utility;
using NINA.ViewModel.Interfaces;
using NINA.ViewModel.Sequencer;
using NINA.ViewModel.Sequencer.SimpleSequence;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.SequenceItem.Imaging;
using NINA.WPF.Base.Interfaces.Mediator;

namespace Astrographer.Nina;

/// <summary>
/// Follows NINA through the night and tells the session tracker: a sequence (the simple sequencer's or the
/// advanced one) starting, getting past its checklist, and finishing, each of its light exposures starting, each
/// light frame saved (with its HFR, stars, guiding RMS and a small JPEG of it), autofocus runs, meridian flips, guiding stopping and starting,
/// and the safety monitor. Only while linked.
/// </summary>
[Export(typeof(NinaWatcher))]
[PartCreationPolicy(CreationPolicy.Shared)]
public sealed class NinaWatcher : IFocuserConsumer, ICameraConsumer {
    const int PreviewWidth = 720;

    readonly Connection connection;
    readonly ISequenceMediator sequence;
    readonly IImageSaveMediator images;
    readonly IGuiderMediator guider;
    readonly ITelescopeMediator telescope;
    readonly ISafetyMonitorMediator safety;
    readonly IFocuserMediator focuser;
    readonly ICameraMediator camera;
    readonly IProfileService profiles;
    DispatcherTimer ticks;
    bool started;
    bool sequenceHooked;
    /// <summary>The root of the sequence under way, the simple sequencer's or the advanced one's; null outside one.</summary>
    ISequenceRootContainer running;
    /// <summary>When the exposure last seen ends, in NINA's local time: the camera's state comes again and again during one.</summary>
    DateTime exposureEnds;

    [ImportingConstructor]
    public NinaWatcher(
        Connection connection,
        ISequenceMediator sequence,
        IImageSaveMediator images,
        IGuiderMediator guider,
        ITelescopeMediator telescope,
        ISafetyMonitorMediator safety,
        IFocuserMediator focuser,
        ICameraMediator camera,
        IProfileService profiles) {
        this.connection = connection;
        this.sequence = sequence;
        this.images = images;
        this.guider = guider;
        this.telescope = telescope;
        this.safety = safety;
        this.focuser = focuser;
        this.camera = camera;
        this.profiles = profiles;
    }

    SessionTracker Tracker => connection.Tracker;

    public void Start() {
        if (started) {
            return;
        }
        started = true;
        // On NINA's UI thread: plugins may be started on another one, with no dispatcher running.
        ticks = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => {
            HookSequence();
            Safely("sequence running", CheckRunning);
            Safely("tick", Tracker.Tick);
        }, System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher);
        Safely("hooking image saves", () => images.ImageSaved += OnImageSaved);
        Safely("hooking the guider", () => {
            guider.GuidingStarted += OnGuidingStarted;
            guider.GuidingStopped += OnGuidingStopped;
        });
        Safely("hooking the mount", () => {
            telescope.BeforeMeridianFlip += OnBeforeFlip;
            telescope.AfterMeridianFlip += OnAfterFlip;
        });
        Safely("hooking the safety monitor", () => safety.IsSafeChanged += OnSafeChanged);
        Safely("hooking the focuser", () => focuser.RegisterConsumer(this));
        Safely("hooking the camera", () => camera.RegisterConsumer(this));
        HookSequence();
    }

    /// <summary>
    /// NINA loads plugins before its sequencer is ready, and until then adding a handler to the sequence
    /// mediator throws. So this is tried at start and on every tick until it works.
    /// </summary>
    void HookSequence() {
        if (sequenceHooked) {
            return;
        }
        try {
            sequence.SequenceStarting += OnSequenceStarting;
        } catch (Exception) {
            return;
        }
        try {
            sequence.SequenceFinished += OnSequenceFinished;
        } catch (Exception e) {
            Safely("unhooking sequence start", () => sequence.SequenceStarting -= OnSequenceStarting);
            Logger.Error("Astrographer: hooking sequence finish", e);
            return;
        }
        sequenceHooked = true;
        Logger.Info("Astrographer: following the sequencer");
    }

    Task OnSequenceStarting(object sender, EventArgs args) {
        Safely("sequence starting", () => {
            running = sender switch {
                ISimpleSequenceVM simple => simple.Sequencer?.MainContainer,
                ISequence2VM advanced => advanced.Sequencer?.MainContainer,
                _ => null,
            };
            var targets = Targets();
            Tracker.SequenceStarting(profiles.ActiveProfile?.Name, targets.Select(t => t.Target?.TargetName ?? ""), EstimatedEnd(targets));
        });
        return Task.CompletedTask;
    }

    /// <summary>
    /// NINA says a sequence is starting before its checklist, which can stop it. Once the sequence's root has
    /// moved on from CREATED it has got past that and is running.
    /// </summary>
    void CheckRunning() {
        if (Tracker.SequencePending && running != null && running.Status != SequenceEntityStatus.CREATED) {
            Tracker.SequenceRunning(EstimatedEnd(Targets()));
        }
    }

    Task OnSequenceFinished(object sender, EventArgs args) {
        Safely("sequence finished", () => {
            // one that ran between two ticks still counts
            CheckRunning();
            var (reason, error) = Outcome(Targets());
            Tracker.SequenceFinished(reason, error);
        });
        // its targets and plan say nothing of frames taken after it
        running = null;
        return Task.CompletedTask;
    }

    void OnImageSaved(object sender, ImageSavedEventArgs args) {
        Safely("image saved", () => {
            if (!connection.IsLinked) {
                return;
            }
            var meta = args.MetaData;
            var name = meta?.Target?.Name;
            // a frame taken outside a sequence has no plan, whatever the sequencer has loaded
            IList<IDeepSkyObjectContainer> targets = running == null ? [] : Targets();
            var container = targets.FirstOrDefault(t => t.Target?.TargetName == name);
            var planned = container == null ? null : Plan.Frames(Steps(container));
            var rms = meta?.Image?.RecordedRMS;
            var coordinates = meta?.Target?.Coordinates;
            var frame = new Frame {
                ImageType = meta?.Image?.ImageType,
                Target = name,
                Profile = profiles.ActiveProfile?.Name,
                RaDegrees = coordinates?.RADegrees,
                DecDegrees = coordinates?.Dec,
                Filter = args.Filter,
                ExposureSeconds = args.Duration,
                Hfr = args.StarDetectionAnalysis?.HFR,
                Stars = args.StarDetectionAnalysis?.DetectedStars,
                RmsArcsec = rms != null && rms.Total > 0 ? rms.Total * rms.Scale : null,
                Temperature = meta?.Camera?.Temperature,
                FramesPlanned = planned,
                EstimatedEnd = EstimatedEnd(targets),
            };
            var saved = Tracker.FrameSaved(frame);
            if (saved != null && connection.SendPreviews && args.Image != null) {
                var jpeg = Jpeg(args.Image);
                if (jpeg != null) {
                    connection.Sender.Preview(new FramePreview(saved.Session, saved.At, frame.Target, frame.Filter, jpeg), saved.Seq);
                }
            }
        });
    }

    Task OnGuidingStarted(object sender, EventArgs args) {
        Safely("guiding started", Tracker.GuidingStarted);
        return Task.CompletedTask;
    }

    Task OnGuidingStopped(object sender, EventArgs args) {
        Safely("guiding stopped", Tracker.GuidingStopped);
        return Task.CompletedTask;
    }

    Task OnBeforeFlip(object sender, BeforeMeridianFlipEventArgs args) {
        Safely("meridian flip", Tracker.MeridianFlipStarting);
        return Task.CompletedTask;
    }

    Task OnAfterFlip(object sender, AfterMeridianFlipEventArgs args) {
        Safely("meridian flip", () => Tracker.MeridianFlipFinished(args.Success));
        return Task.CompletedTask;
    }

    void OnSafeChanged(object sender, IsSafeEventArgs args) => Safely("safety", () => Tracker.SafetyChanged(args.IsSafe));

    // IFocuserConsumer: autofocus runs
    public void AutoFocusRunStarting() => Safely("autofocus", Tracker.AutofocusStarting);

    public void UpdateEndAutoFocusRun(AutoFocusInfo info) =>
        Safely("autofocus", () => Tracker.AutofocusFinished(true, info?.Position, info?.Filter));

    public void UpdateUserFocused(FocuserInfo info) { }

    public void UpdateDeviceInfo(FocuserInfo deviceInfo) { }

    /// <summary>
    /// ICameraConsumer: the camera's state, every couple of seconds and at once when an exposure starts. NINA has no
    /// event for that, but the state then has a new end time. Only the sequence's light exposures count, so not
    /// those of an autofocus run or a plate solve, when no Take Exposure is running.
    /// </summary>
    public void UpdateDeviceInfo(CameraInfo info) {
        if (running == null || info is not { IsExposing: true } || info.ExposureEndTime == exposureEnds || info.ExposureEndTime <= DateTime.Now) {
            return;
        }
        exposureEnds = info.ExposureEndTime;
        Safely("exposure starting", () => {
            CheckRunning();
            var taking = Targets().SelectMany(Exposures).FirstOrDefault(e => e.Status == SequenceEntityStatus.RUNNING);
            if (taking?.ImageType == CaptureSequence.ImageTypes.LIGHT) {
                Tracker.ExposureStarted(taking.ExposureTime, new DateTimeOffset(exposureEnds));
            }
        });
    }

    /// <summary>
    /// The targets of the sequence under way, in order; when its root isn't known, the advanced sequence's, then
    /// the simple sequencer's.
    /// </summary>
    IList<IDeepSkyObjectContainer> Targets() {
        try {
            if (running is ISequenceRootContainer root) {
                return ItemUtility.LookForTargetsDownwards(root) ?? [];
            }
            var advanced = sequence.GetAllTargetsInAdvancedSequence() ?? [];
            return advanced.Count > 0 ? advanced : sequence.GetAllTargetsInSimpleSequence() ?? [];
        } catch (Exception) {
            return [];
        }
    }

    /// <summary>
    /// How the sequence ended, from its targets: one failed is an error, all done is finished, anything left
    /// to do means it was stopped.
    /// </summary>
    static (string Reason, string Error) Outcome(IList<IDeepSkyObjectContainer> targets) {
        var failed = targets.FirstOrDefault(t => t.Status == SequenceEntityStatus.FAILED);
        if (failed != null) {
            return ("error", $"{failed.Target?.TargetName ?? "A target"} failed in the sequence.");
        }
        var left = targets.Any(t => t.Status is SequenceEntityStatus.CREATED or SequenceEntityStatus.RUNNING);
        return (left ? "stopped" : "finished", null);
    }

    /// <summary>
    /// A target's exposure steps: the advanced sequencer's Smart Exposure and Take Many Exposures, and the
    /// simple sequencer's rows that are switched on. Each plans its loop's iterations.
    /// </summary>
    static List<ExposureStep> Steps(ISequenceContainer container) {
        var steps = new List<ExposureStep>();
        foreach (var item in Walk(container)) {
            var (loop, exposure) = item switch {
                SmartExposure smart => (smart.GetLoopCondition() as LoopCondition, smart.GetTakeExposure() as TakeExposure),
                TakeManyExposures many => (many.GetLoopCondition() as LoopCondition, many.GetTakeExposure() as TakeExposure),
                ISimpleExposure row when row.Enabled => (row.GetLoopCondition() as LoopCondition, row.GetTakeExposure() as TakeExposure),
                _ => (null, null),
            };
            if (loop != null && item.Status != SequenceEntityStatus.DISABLED) {
                steps.Add(new ExposureStep(loop.Iterations, loop.CompletedIterations, exposure?.ExposureTime ?? double.NaN));
            }
        }
        return steps;
    }

    /// <summary>Every Take Exposure in a target, whatever holds it.</summary>
    static IEnumerable<TakeExposure> Exposures(ISequenceContainer container) =>
        Walk(container).Select(item => item switch {
            SmartExposure smart => smart.GetTakeExposure() as TakeExposure,
            TakeManyExposures many => many.GetTakeExposure() as TakeExposure,
            ISimpleExposure row => row.GetTakeExposure() as TakeExposure,
            _ => item as TakeExposure,
        }).Where(exposure => exposure != null);

    static IEnumerable<ISequenceItem> Walk(ISequenceContainer container) {
        foreach (var item in container.Items) {
            yield return item;
            if (item is ISequenceContainer inner and not SmartExposure and not TakeManyExposures and not ISimpleExposure) {
                foreach (var nested in Walk(inner)) {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>
    /// When the sequence should finish: the frames its targets still have to take (see <see cref="Plan"/>).
    /// Null when that can't be told (a target looping until a time, say).
    /// </summary>
    DateTimeOffset? EstimatedEnd(IList<IDeepSkyObjectContainer> targets) {
        try {
            var steps = targets
                .Where(target => target.Status is SequenceEntityStatus.CREATED or SequenceEntityStatus.RUNNING)
                .SelectMany(target => Steps(target));
            var download = profiles.ActiveProfile?.SequenceSettings?.EstimatedDownloadTime ?? TimeSpan.Zero;
            return Plan.Remaining(steps, download) is TimeSpan left ? DateTimeOffset.UtcNow + left : null;
        } catch (Exception) {
            return null;
        }
    }

    /// <summary>The frame as NINA shows it, scaled down to a JPEG small enough to send at every frame.</summary>
    static byte[] Jpeg(BitmapSource image) {
        try {
            var scale = Math.Min(1.0, (double)PreviewWidth / image.PixelWidth);
            BitmapSource small = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
            if (small.Format != PixelFormats.Bgr24 && small.Format != PixelFormats.Gray8) {
                small = new FormatConvertedBitmap(small, PixelFormats.Bgr24, null, 0);
            }
            foreach (var quality in new[] { 75, 55, 35 }) {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(small));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                if (stream.Length <= 280_000) {
                    return stream.ToArray();
                }
            }
        } catch (Exception e) {
            Logger.Warning($"Astrographer: no preview for this frame: {e.Message}");
        }
        return null;
    }

    /// <summary>NINA's own work must never fail for this plugin's sake.</summary>
    static void Safely(string what, Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Error($"Astrographer: {what}", e);
        }
    }

    public void Dispose() {
        if (!started) {
            return;
        }
        started = false;
        ticks?.Stop();
        if (sequenceHooked) {
            sequenceHooked = false;
            Safely("unhooking the sequence", () => {
                sequence.SequenceStarting -= OnSequenceStarting;
                sequence.SequenceFinished -= OnSequenceFinished;
            });
        }
        Safely("unhooking image saves", () => images.ImageSaved -= OnImageSaved);
        Safely("unhooking the guider", () => {
            guider.GuidingStarted -= OnGuidingStarted;
            guider.GuidingStopped -= OnGuidingStopped;
        });
        Safely("unhooking the mount", () => {
            telescope.BeforeMeridianFlip -= OnBeforeFlip;
            telescope.AfterMeridianFlip -= OnAfterFlip;
        });
        Safely("unhooking the safety monitor", () => safety.IsSafeChanged -= OnSafeChanged);
        Safely("unhooking the focuser", () => focuser.RemoveConsumer(this));
        Safely("unhooking the camera", () => camera.RemoveConsumer(this));
    }
}
