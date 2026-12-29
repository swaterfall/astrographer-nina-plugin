namespace Astrographer.Nina.Core;

/// <summary>
/// Sends the queue to Astrographer in the background: at once when an event is added, in batches, waiting
/// longer and longer between tries while the server can't be reached. A frame's preview follows once its
/// frame_saved event has gone; only the newest is kept, as an older one is of no use once there is a newer.
/// </summary>
public sealed class Sender : IDisposable {
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(5);

    readonly EventQueue queue;
    readonly PluginApi api;
    readonly Func<string?> token;
    readonly SemaphoreSlim wake = new(0);
    readonly CancellationTokenSource stop = new();
    readonly object gate = new();
    FramePreview? preview;
    int previewSeq;
    bool sendPreviews;
    Task? loop;

    public Sender(EventQueue queue, PluginApi api, Func<string?> token) {
        this.queue = queue;
        this.api = api;
        this.token = token;
        queue.Added += Wake;
    }

    /// <summary>The server said the token is no longer good: the install was unlinked in the app.</summary>
    public event Action? Unlinked;

    /// <summary>What happened last: a sentence for the plugin's page.</summary>
    public event Action<string>? Status;

    /// <summary>Whether frames' previews are sent. Off until the user turns it on; turning it off drops one waiting.</summary>
    public bool SendPreviews {
        get { lock (gate) return sendPreviews; }
        set {
            lock (gate) {
                sendPreviews = value;
                if (!value) {
                    preview = null;
                }
            }
        }
    }

    public void Start() {
        loop ??= Task.Run(() => Run(stop.Token));
    }

    public void Wake() {
        if (wake.CurrentCount == 0) {
            wake.Release();
        }
    }

    /// <summary>The newest frame's preview, to follow its frame_saved event (seq).</summary>
    public void Preview(FramePreview frame, int seq) {
        lock (gate) {
            // unlinked while the frame was being shrunk: it must not wait for whoever links next
            if (!sendPreviews || token() == null) {
                return;
            }
            preview = frame;
            previewSeq = seq;
        }
        Wake();
    }

    /// <summary>
    /// Drops the preview waiting to go, when this computer is unlinked: it belongs to the account that was linked.
    /// Call it once the token is gone, so that no other can be kept after it.
    /// </summary>
    public void ClearPreview() {
        lock (gate) preview = null;
    }

    async Task Run(CancellationToken cancel) {
        var wait = FirstRetry;
        while (!cancel.IsCancellationRequested) {
            bool more;
            try {
                more = await SendSome(cancel);
                wait = FirstRetry;
            } catch (ApiException e) when (e.Transient) {
                Status?.Invoke(e.Message + $" Trying again in {Describe(wait)}.");
                await Sleep(wait, cancel);
                wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, LongestRetry.Ticks));
                continue;
            } catch (OperationCanceledException) {
                return;
            } catch (Exception e) {
                Status?.Invoke("Couldn't send to Astrographer: " + e.Message);
                await Sleep(LongestRetry, cancel);
                continue;
            }
            if (!more) {
                // nothing left: sleep until woken, or now and then to be sure
                try {
                    await wake.WaitAsync(TimeSpan.FromMinutes(1), cancel);
                } catch (OperationCanceledException) {
                    return;
                }
            }
        }
    }

    /// <summary>One batch of events, or the waiting preview. Whether there is more to send.</summary>
    internal async Task<bool> SendSome(CancellationToken cancel) {
        var key = token();
        if (key == null) {
            return false;
        }
        var batch = queue.Peek(100);
        if (batch.Count > 0) {
            try {
                var result = await api.SendEvents(batch, key, cancel);
                Status?.Invoke($"Sent {DescribeCount(result.Stored + result.Duplicates)} at {DateTime.Now:HH:mm}.");
            } catch (ApiException e) when (e.Status == 401) {
                Unlinked?.Invoke();
                return false;
            } catch (ApiException e) when (!e.Transient && e.Status != 413) {
                // the whole batch refused, and it would be again: let it go rather than block the rest
                Status?.Invoke("Astrographer refused some events: " + e.Message);
            }
            queue.Remove(batch);
            return true;
        }

        FramePreview? frame;
        lock (gate) {
            frame = preview;
        }
        if (frame == null || !queue.HasSent(frame.Session, previewSeq)) {
            return false;
        }
        try {
            await api.SendPreview(frame, key, cancel);
        } catch (ApiException e) when (e.Status == 401) {
            Unlinked?.Invoke();
            return false;
        } catch (ApiException e) when (!e.Transient) {
            // too big, not a JPEG, or a session the server never had: that preview won't ever go
        }
        lock (gate) {
            if (ReferenceEquals(preview, frame)) {
                preview = null;
            }
        }
        return true;
    }

    static string DescribeCount(int count) => count == 1 ? "1 event" : $"{count} events";

    static string Describe(TimeSpan wait) =>
        wait.TotalMinutes >= 1 ? $"{wait.TotalMinutes:0} min" : $"{wait.TotalSeconds:0} s";

    static async Task Sleep(TimeSpan wait, CancellationToken cancel) {
        try {
            await Task.Delay(wait, cancel);
        } catch (OperationCanceledException) {
        }
    }

    public void Dispose() {
        queue.Added -= Wake;
        stop.Cancel();
        try {
            loop?.Wait(TimeSpan.FromSeconds(2));
        } catch (AggregateException) {
        }
        stop.Dispose();
    }
}
