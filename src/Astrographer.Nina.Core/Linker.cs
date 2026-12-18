namespace Astrographer.Nina.Core;

/// <summary>
/// Linking this NINA install to an Astrographer account, the way a TV signs in: the plugin asks for a code,
/// shows it, and waits while the person types it into the app (Account › NINA › Connect NINA). The token
/// that comes back is the install's from then on, until it is unlinked in the app.
/// </summary>
public sealed class Linker {
    readonly PluginApi api;
    readonly Func<TimeSpan, CancellationToken, Task> delay;

    public Linker(PluginApi api, Func<TimeSpan, CancellationToken, Task>? delay = null) {
        this.api = api;
        this.delay = delay ?? Task.Delay;
    }

    /// <summary>
    /// Gets a code, hands it to showCode (formatted XXX-XXX), and waits until it is typed in, runs out, or
    /// is cancelled. Returns the linked account, or null if the code ran out.
    /// </summary>
    public async Task<Linked?> Link(string name, Action<string, DateTimeOffset> showCode, CancellationToken cancel) {
        var start = await api.StartLink(name, cancel);
        var expires = DateTimeOffset.UtcNow.AddSeconds(start.ExpiresIn);
        showCode(start.Code, expires);
        var interval = TimeSpan.FromSeconds(Math.Max(start.Interval, 2));
        while (true) {
            await delay(interval, cancel);
            LinkPoll poll;
            try {
                poll = await api.PollLink(start.PollSecret, cancel);
            } catch (ApiException e) when (e.Transient) {
                // keep waiting through a dropped connection, as long as the code lasts
                if (DateTimeOffset.UtcNow > expires) {
                    return null;
                }
                continue;
            }
            switch (poll.Status) {
                case "linked" when poll.Token != null:
                    return new Linked(poll.Token, poll.Username ?? "");
                case "pending":
                    continue;
                default:
                    return null;
            }
        }
    }
}

public sealed record Linked(string Token, string Username);
