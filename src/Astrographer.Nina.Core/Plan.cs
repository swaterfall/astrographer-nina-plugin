namespace Astrographer.Nina.Core;

/// <summary>One exposure step of a sequence: how many frames it plans, how many it has taken, and how long each is.</summary>
public sealed record ExposureStep(int Planned, int Done, double ExposureSeconds);

/// <summary>
/// What a sequence's exposure steps add up to. NINA's target containers don't estimate their own length,
/// so the plugin adds up their exposure steps: the frames still to take, each its exposure plus the profile's
/// estimated download time. Slews, autofocus runs and flips aren't counted, so the end is a little early.
/// </summary>
public static class Plan {
    public static int? Frames(IEnumerable<ExposureStep> steps) {
        var total = steps.Sum(step => Math.Max(0, step.Planned));
        return total > 0 ? total : null;
    }

    public static int Done(IEnumerable<ExposureStep> steps) => steps.Sum(step => Math.Clamp(step.Done, 0, Math.Max(0, step.Planned)));

    /// <summary>The time the steps still need, or null when there's nothing left or it can't be told.</summary>
    public static TimeSpan? Remaining(IEnumerable<ExposureStep> steps, TimeSpan download) {
        var seconds = 0.0;
        foreach (var step in steps) {
            if (!double.IsFinite(step.ExposureSeconds) || step.ExposureSeconds < 0) {
                continue;
            }
            var left = Math.Max(0, step.Planned - Math.Max(0, step.Done));
            seconds += left * (step.ExposureSeconds + Math.Max(0, download.TotalSeconds));
        }
        return seconds > 0 && seconds < TimeSpan.FromDays(1).TotalSeconds ? TimeSpan.FromSeconds(seconds) : null;
    }
}
