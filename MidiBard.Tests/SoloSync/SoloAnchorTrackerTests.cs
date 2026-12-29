using MidiBard.SoloSync;

namespace MidiBard.Tests.SoloSync;

public class SoloAnchorTrackerTests
{
    [Fact]
    public void EarlyPerformersWaitForTheLatest()
    {
        var tracker = new SoloAnchorTracker();
        tracker.Observe(1, 1658);
        tracker.Observe(2, 1862);
        tracker.Observe(3, 1671);

        tracker.FirstArrivalSince(1000).ShouldBe(1658);
        tracker.GetDelays(1000).ShouldBe(new Dictionary<uint, int> { [1] = 200, [2] = 0, [3] = 200 }, ignoreOrder: true);
    }

    [Fact]
    public void LaterPacketsDoNotMoveTheAnchor_ANewSessionDoes()
    {
        var tracker = new SoloAnchorTracker();
        tracker.Observe(1, 1000);
        tracker.Observe(1, 1700);
        tracker.Observe(1, 2150);
        tracker.FirstArrivalSince(0).ShouldBe(1000);

        tracker.Observe(1, 9000);
        tracker.FirstArrivalSince(0).ShouldBe(9000);
        tracker.FirstArrivalSince(9001).ShouldBeNull();
    }

    [Fact]
    public void SomeoneWhoStartedMuchLaterIsLeftOut()
    {
        var tracker = new SoloAnchorTracker();
        tracker.Observe(1, 1000);
        tracker.Observe(2, 1100);
        tracker.Observe(3, 3000);

        tracker.GetDelays(500).ShouldBe(new Dictionary<uint, int> { [1] = 100, [2] = 0 }, ignoreOrder: true);
    }
}
