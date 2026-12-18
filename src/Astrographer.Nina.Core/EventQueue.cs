namespace Astrographer.Nina.Core;

/// <summary>
/// Events waiting to go to Astrographer, kept in a file so that none are lost to a dropped connection or NINA
/// closing: a night at a remote site can lose the internet for an hour, and the events then go when it is
/// back. The server keeps each (session, seq) once, so sending one twice after a crash does no harm.
/// </summary>
public sealed class EventQueue {
    /// <summary>A night's events are a few hundred; past this the oldest go, so a dead link can't fill a disk.</summary>
    public const int MaxEvents = 20_000;

    readonly string path;
    readonly object gate = new();
    readonly List<NinaEvent> events = [];

    public EventQueue(string path) {
        this.path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path)) {
            foreach (var line in File.ReadLines(path)) {
                if (NinaEvent.FromLine(line) is NinaEvent stored) {
                    events.Add(stored);
                }
            }
        }
    }

    public int Count {
        get { lock (gate) return events.Count; }
    }

    public event Action? Added;

    public void Add(NinaEvent e) {
        lock (gate) {
            events.Add(e);
            if (events.Count > MaxEvents) {
                events.RemoveRange(0, events.Count - MaxEvents);
                Save();
            } else {
                File.AppendAllText(path, e.ToLine() + "\n");
            }
        }
        Added?.Invoke();
    }

    /// <summary>The oldest events, up to max, without taking them off.</summary>
    public IReadOnlyList<NinaEvent> Peek(int max) {
        lock (gate) return events.Take(max).ToList();
    }

    /// <summary>Takes off events that have been sent (or that the server refused for good).</summary>
    public void Remove(IReadOnlyCollection<NinaEvent> sent) {
        lock (gate) {
            var keys = sent.Select(e => (e.Session, e.Seq)).ToHashSet();
            events.RemoveAll(e => keys.Contains((e.Session, e.Seq)));
            Save();
        }
    }

    /// <summary>Whether everything of the session up to seq has been sent: a preview may then follow its frame.</summary>
    public bool HasSent(string session, int seq) {
        lock (gate) return !events.Any(e => e.Session == session && e.Seq <= seq);
    }

    public void Clear() {
        lock (gate) {
            events.Clear();
            Save();
        }
    }

    void Save() {
        var temporary = path + ".tmp";
        File.WriteAllLines(temporary, events.Select(e => e.ToLine()));
        File.Move(temporary, path, overwrite: true);
    }
}
