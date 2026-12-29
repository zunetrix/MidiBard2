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
    public void SameBatchGetsTheSameDelay()
    {
        var tracker = new SoloAnchorTracker();
        tracker.Observe(1, 1000);
        tracker.Observe(2, 1001.5);
        tracker.Observe(3, 1225.5); // 225.5 and 224 ms: either side of a rounding step

        tracker.GetDelays(500).ShouldBe(new Dictionary<uint, int> { [1] = 200, [2] = 200, [3] = 0 }, ignoreOrder: true);
    }

    [Fact]
    public void PerformersWithDifferentGridsHitTheSameSlot()
    {
        // Two grids 33 ms apart, one performer 200 ms early: with the game's rule, every note sounds together
        const double start = 10_000;
        (double Session, double Arrival, int Delay)[] performers = [(start - 45, 10_650, 200), (start - 12, 10_850, 0)];

        for (var i = 0; i < 100; i++)
        {
            var sounds = performers.Select(p =>
            {
                var press = SoloAnchorTracker.GetPressTime(start + 1426 + i * 37, start, p.Session, p.Delay);
                var intoSlot = (press - p.Session) % SoloGridTracker.SlotMs;
                intoSlot.ShouldBe(25, 0.001);
                return p.Arrival + 1000 + Math.Floor((press - p.Session) / SoloGridTracker.SlotMs) * SoloGridTracker.SlotMs;
            }).ToList();

            sounds[0].ShouldBe(sounds[1], 0.001);
        }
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
