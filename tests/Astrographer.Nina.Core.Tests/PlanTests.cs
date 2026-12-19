using Astrographer.Nina.Core;
using Xunit;

namespace Astrographer.Nina.Core.Tests;

public class PlanTests {
    [Fact]
    public void Fifty_frames_of_fifty_seconds_plan_fifty_frames_and_take_their_exposures_and_downloads() {
        ExposureStep[] steps = [new(50, 0, 50)];

        Assert.Equal(50, Plan.Frames(steps));
        Assert.Equal(TimeSpan.FromSeconds(50 * 52), Plan.Remaining(steps, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void What_is_left_counts_only_frames_still_to_take() {
        ExposureStep[] steps = [new(20, 20, 300), new(30, 10, 120)];

        Assert.Equal(50, Plan.Frames(steps));
        Assert.Equal(30, Plan.Done(steps));
        Assert.Equal(TimeSpan.FromSeconds(20 * 120), Plan.Remaining(steps, TimeSpan.Zero));
    }

    [Fact]
    public void Nothing_planned_or_nothing_left_is_unknown() {
        Assert.Null(Plan.Frames([]));
        Assert.Null(Plan.Remaining([], TimeSpan.Zero));
        Assert.Null(Plan.Remaining([new(10, 10, 60)], TimeSpan.Zero));
        Assert.Null(Plan.Remaining([new(10, 0, double.NaN)], TimeSpan.Zero));
    }

    [Fact]
    public void A_plan_longer_than_a_day_is_unknown() {
        Assert.Null(Plan.Remaining([new(1000, 0, 600)], TimeSpan.Zero));
    }
}
