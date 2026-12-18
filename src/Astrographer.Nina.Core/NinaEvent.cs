using System.Text.Json;
using System.Text.Json.Nodes;

namespace Astrographer.Nina.Core;

/// <summary>
/// One thing that happened in a session, as Astrographer's server takes it: the session's
/// id, the event's number within it (so one sent twice is stored once), its type, when, and its fields.
/// </summary>
public sealed record NinaEvent(string Session, int Seq, string Type, DateTimeOffset At, JsonObject Data) {
    public object ToWire() => new {
        session = Session,
        seq = Seq,
        type = Type,
        at = At.UtcDateTime.ToString("O"),
        data = Data,
    };

    public string ToLine() => JsonSerializer.Serialize(new Stored(Session, Seq, Type, At, Data));

    public static NinaEvent? FromLine(string line) {
        try {
            var stored = JsonSerializer.Deserialize<Stored>(line);
            return stored == null ? null : new NinaEvent(stored.Session, stored.Seq, stored.Type, stored.At, stored.Data ?? []);
        } catch (JsonException) {
            return null;
        }
    }

    sealed record Stored(string Session, int Seq, string Type, DateTimeOffset At, JsonObject? Data);
}

/// <summary>
/// The fields of an event, leaving out what isn't known: NaN, a missing value or an empty string.
/// </summary>
public sealed class EventData {
    readonly JsonObject fields = [];

    public EventData Add(string key, string? value) {
        if (!string.IsNullOrWhiteSpace(value)) {
            fields[key] = value.Trim();
        }
        return this;
    }

    public EventData Add(string key, double? value, int decimals = 2) {
        if (value is double number && double.IsFinite(number)) {
            fields[key] = Math.Round(number, decimals);
        }
        return this;
    }

    public EventData Add(string key, int? value) {
        if (value is int number) {
            fields[key] = number;
        }
        return this;
    }

    public EventData Add(string key, bool value) {
        fields[key] = value;
        return this;
    }

    public EventData Add(string key, DateTimeOffset? value) {
        if (value is DateTimeOffset when) {
            fields[key] = when.UtcDateTime.ToString("O");
        }
        return this;
    }

    public EventData Add(string key, IEnumerable<string> values) {
        var list = new JsonArray();
        foreach (var value in values.Where(v => !string.IsNullOrWhiteSpace(v)).Take(50)) {
            list.Add(value.Trim());
        }
        fields[key] = list;
        return this;
    }

    public JsonObject ToJson() => (JsonObject)fields.DeepClone();
}
