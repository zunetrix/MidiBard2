using MidiBard.BardSync;

namespace MidiBard.Tests.BardSync;

public class SyncAnchorBookTests
{
    private readonly SyncAnchorBook _book = new();

    private void Arrive(uint entity, double start, double arrival, double now, bool listener = false, uint reporter = 100)
        => _book.Observe(new SyncArrival { Entity = entity, StartMs = start, ArrivalMs = arrival, FromListener = listener, Reporter = reporter }, now);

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
        foreach (var (arrival, reporter) in new[] { (930, 2u), (745, 3u), (750, 4u) })
            Arrive(1, 0, arrival, 760, reporter: reporter);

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
    public void ALateListenerAndASoundThatMovedChangeTheDecision()
    {
        _book.Start(0, _ => false);
        Arrive(1, 0, 850, 850, reporter: 2);
        _book.Decide(1101, 1, 8).ShouldHaveSingleItem().ArrivalMs.ShouldBe(850);

        Arrive(1, 0, 740, 1110, listener: true);
        _book.Decide(1111, 1, 8).ShouldHaveSingleItem().ArrivalMs.ShouldBe(740);

        Arrive(1, 0, 1080, 5000, listener: true);
        _book.Decide(5001, 1, 8).ShouldHaveSingleItem().ArrivalMs.ShouldBe(1080);
        _book.Decide(5002, 1, 8).ShouldBeEmpty();
    }

    [Fact]
    public void APerformerThatAsksAgainGetsTheSameAnchor()
    {
        _book.Start(0, _ => false);
        _book.Expect(new SyncOpening { Entity = 1, StartMs = 0 });
        Arrive(1, 0, 750, 751, listener: true);
        var anchor = _book.Decide(752, 1, 8).ShouldHaveSingleItem();

        _book.Expect(new SyncOpening { Entity = 1, StartMs = 8 });

        _book.Decide(2500, 1, 8).ShouldHaveSingleItem().ShouldBe(anchor);
        _book.Decide(2501, 1, 8).ShouldBeEmpty();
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
        var watch = new SyncArrivalWatch();
        watch.Observe(1, 200); // left over from the session before
        watch.Expect(new SyncOpening { Entity = 1, StartMs = 1000 });
        watch.Collect(1600, false).ShouldBeEmpty();
        watch.Observe(2, 1700);
        watch.Observe(1, 1780);
        watch.Observe(1, 2280);

        watch.Collect(2300, false).ShouldHaveSingleItem().ArrivalMs.ShouldBe(1780);
        watch.Collect(2300, false).ShouldBeEmpty();
        watch.IsOpen(1, 2300).ShouldBeTrue();
        watch.IsOpen(1, 3300).ShouldBeFalse();
    }

    [Theory]
    [InlineData(50, 0)]
    [InlineData(13, 987)]
    public void APacketThatComesJustBeforeTheEndIsTooLate(int leftMs, int movedMs)
    {
        var watch = new SyncArrivalWatch();
        watch.Expect(new SyncOpening { Entity = 1, StartMs = 1000 });
        watch.Observe(1, 1700); // sounds from 2700 to 3200
        watch.Collect(1701, true).ShouldHaveSingleItem().ArrivalMs.ShouldBe(1700);

        watch.Observe(1, 3200 - leftMs);

        var moved = watch.Collect(3200, true);
        (moved.Count == 0 ? 0 : moved.Single().ArrivalMs - 1700).ShouldBe(movedMs);
    }

    [Fact]
    public void WatchReportsAgainWhenAsked()
    {
        var watch = new SyncArrivalWatch();
        var opening = new SyncOpening { Entity = 1, StartMs = 1000 };
        watch.Expect(opening);
        watch.Observe(1, 1780);
        var arrival = watch.Collect(1800, true).ShouldHaveSingleItem();
        watch.Observe(1, 2300);

        watch.Expect(opening with { StartMs = 1010 });

        watch.Collect(3100, true).ShouldHaveSingleItem().ShouldBe(arrival);
    }

    /// <summary>
    /// A bard of a recorded song (2026-12-29), seconds. Its session opened at 156.6 with 0.2 s of the one before left to
    /// play: the first notes sounded at 156.80 and 157.45, then nothing was left and the note of 157.94 sounded at 158.92.
    /// </summary>
    [Fact]
    public void WatchFollowsASessionPutBehindAnotherAndThenRunDry()
    {
        double[] before = [151.303, 151.953, 152.386, 152.820, 153.270, 153.753, 154.253, 154.903, 155.353];
        var watch = new SyncArrivalWatch();
        foreach (var time in before)
            watch.Observe(1, time * 1000);

        watch.Expect(new SyncOpening { Entity = 1, StartMs = 155_700 });
        watch.Observe(1, 156_603);
        watch.Collect(156_610, true).ShouldHaveSingleItem().ArrivalMs.ShouldBe(155_803, 0.01); // sounds at 156.803

        watch.Observe(1, 157_253);
        watch.Collect(157_260, true).ShouldBeEmpty();

        watch.Observe(1, 157_937);
        watch.Collect(157_940, true).ShouldHaveSingleItem().ArrivalMs.ShouldBe(156_937, 0.01); // third packet at 158.937
    }

    [Fact]
    public void AListenerThatMovesAwayFromThePerformersIsNotFollowed()
    {
        _book.Start(0, _ => false);
        Arrive(1, 0, 850, 850, listener: true);
        Arrive(1, 0, 840, 851, reporter: 2);
        Arrive(1, 0, 860, 852, reporter: 3);
        _book.Decide(853, 1, 3).ShouldHaveSingleItem().ArrivalMs.ShouldBe(850);

        // 2026-12-30: the game of the only listener froze for 3 s, and every bard was moved 2.8 s ahead
        Arrive(1, 0, 2300, 5000, listener: true);

        _book.Decide(5001, 1, 3).ShouldAllBe(a => Math.Abs(a.ArrivalMs - 850) <= 25);
    }

    [Fact]
    public void ASlowListenerMeasuresEveryBardAlike()
    {
        const double latency = 600;
        _book.Start(0, _ => false);
        for (var bard = 1u; bard <= 8; bard++)
        {
            Arrive(bard, 0, 800, 800, reporter: 20);
            Arrive(bard, 0, 800, 800, reporter: 21);
            // Around the limit: some a little under, some over
            Arrive(bard, 0, 800 + latency + bard * 10, 1500, listener: true);
        }

        var anchors = _book.Decide(1501, 1, 8);

        anchors.Count.ShouldBe(8);
        anchors.ShouldAllBe(a => !a.Restart);
        (anchors.Max(a => a.ArrivalMs) - anchors.Min(a => a.ArrivalMs)).ShouldBeLessThanOrEqualTo(80);
    }

    [Fact]
    public void ASlowPerformerIsCorrectedNotRestarted()
    {
        _book.Start(0, _ => false);
        Arrive(1, 0, 925 + 600, 1530, listener: true);
        Arrive(1, 0, 925 + 610, 1540, reporter: 2);

        var anchor = _book.Decide(1541, 1, 3).ShouldHaveSingleItem();

        anchor.Restart.ShouldBeFalse();
        anchor.ArrivalMs.ShouldBe(1525);
    }

    [Fact]
    public void ABardHeldBackForSecondsRestartsOnlyWhenTwoClientsSaySo()
    {
        _book.Start(0, _ => false);
        Arrive(1, 0, 4000, 4000, reporter: 2);
        _book.Decide(4300, 0, 3).ShouldBeEmpty();

        Arrive(1, 0, 4010, 4310, reporter: 3);

        _book.Decide(4311, 0, 3).ShouldHaveSingleItem().Restart.ShouldBeTrue();
        _book.Decide(4312, 0, 3).ShouldBeEmpty();
        // The next session is measured as usual
        Arrive(1, 9000, 9850, 9850, reporter: 2);
        Arrive(1, 9000, 9860, 9860, reporter: 3);
        _book.Decide(9861, 0, 3).ShouldHaveSingleItem().Restart.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFrozenClientReportsNothingUntilItsGamePlayedEverything(bool tickFirst)
    {
        var watch = new SyncArrivalWatch();
        void Run(double from, double to)
        {
            for (var t = from; t <= to; t += 16)
                watch.Tick(t);
        }

        Run(1000, 1770);
        watch.Expect(new SyncOpening { Entity = 1, StartMs = 1000 });
        watch.Observe(1, 1780);
        watch.Collect(1781, true).ShouldHaveSingleItem();
        Run(1781, 2000);

        // Frozen for 3 s: six packets at once
        if (tickFirst)
            watch.Tick(5000);
        for (var i = 0; i < 6; i++)
            watch.Observe(1, 5000 + i);
        Run(5010, 5290);
        watch.Observe(1, 5300);
        watch.Expect(new SyncOpening { Entity = 1, StartMs = 1000 }); // asks again
        watch.Collect(5301, true).ShouldBeEmpty();

        // A session after a rest is measured again
        Run(5301, 8700);
        watch.Expect(new SyncOpening { Entity = 1, StartMs = 8000 });
        watch.Observe(1, 8750);
        watch.Collect(8751, true).ShouldHaveSingleItem().ArrivalMs.ShouldBe(8750);
    }
}
