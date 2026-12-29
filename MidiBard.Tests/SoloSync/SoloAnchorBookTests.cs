using MidiBard.SoloSync;

namespace MidiBard.Tests.SoloSync;

public class SoloAnchorBookTests
{
    private readonly SoloAnchorBook _book = new();

    private void Arrive(uint entity, double start, double arrival, double now, bool listener = false)
        => _book.Observe(new SoloArrival { Entity = entity, StartMs = start, ArrivalMs = arrival, FromListener = listener }, now);

    [Fact]
    public void TheListenerDecidesOverThePerformers()
    {
        _book.Start(0, _ => false);
        Arrive(1, 0, 750, 760);
        Arrive(1, 0, 760, 770);
        _book.Decide(780, listeners: 1, performers: 8).ShouldBeEmpty();
        Arrive(1, 0, 930, 940, listener: true);

        _book.Decide(941, 1, 8).ShouldHaveSingleItem().ArrivalMs.ShouldBe(930);
        _book.Decide(2000, 1, 8).ShouldBeEmpty(); // once
    }

    [Fact]
    public void ASilentListenerIsNotWaitedForForever()
    {
        _book.Start(0, _ => false);
        foreach (var arrival in new[] { 930, 745, 750 })
            Arrive(1, 0, arrival, 760);

        _book.Decide(1000, 1, 8).ShouldBeEmpty();
        _book.Decide(1011, 1, 8).ShouldHaveSingleItem().ArrivalMs.ShouldBe(750);
    }

    [Fact]
    public void ArrivalsOfOneServerBatchAreTheSame()
    {
        _book.Start(0, _ => false);
        Arrive(1, 0, 749, 750, true);
        Arrive(2, 3, 756, 757, true);
        Arrive(3, 5, 800, 801, true);

        _book.Decide(900, 1, 3).Select(a => a.ArrivalMs).ShouldBe([749, 749, 800]);
    }

    [Fact]
    public void AResumeKeepsOpenSessionsOnTheSameGrid()
    {
        _book.Start(10_013, _ => false);
        Arrive(1, 10_000, 10_750, 10_751, true);
        var anchor = _book.Decide(10_752, 1, 2).ShouldHaveSingleItem();

        var resumed = _book.Start(12_345, _ => true);

        resumed.ShouldBeInRange(12_345, 12_395);
        ((resumed - 10_013) % 50).ShouldBe(0, 0.001);
        // The first batch has no rounding error, before and after
        var shift = (resumed + anchor.ReferenceMs - anchor.ArrivalMs) / 50;
        shift.ShouldBe(Math.Round(shift), 0.001);
    }

    [Fact]
    public void WatchFindsTheFirstPacketAfterTheOpeningOnly()
    {
        var watch = new SoloArrivalWatch();
        watch.Observe(1, 1200); // left over from the session before
        watch.Expect(new SoloOpening { Entity = 1, StartMs = 1000 });
        watch.Collect(1600, false).ShouldBeEmpty();
        watch.Observe(2, 1700);
        watch.Observe(1, 1780);
        watch.Observe(1, 2280);

        watch.Collect(2300, false).ShouldHaveSingleItem().ArrivalMs.ShouldBe(1780);
        watch.Collect(2300, false).ShouldBeEmpty();
        watch.IsOpen(1, 2300).ShouldBeTrue();
        watch.IsOpen(1, 3300).ShouldBeFalse();
    }
}
