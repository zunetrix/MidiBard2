using MidiBard.BardSync;

namespace MidiBard.Tests.BardSync;

public class SyncGridTrackerTests
{
    [Fact]
    public void NoSendsMeansNoSession()
    {
        var tracker = new SyncGridTracker();

        tracker.GetBoundaryMs(1000).ShouldBeNull();
    }

    [Fact]
    public void SteadySendsGiveTheirOwnPhase()
    {
        var tracker = new SyncGridTracker();
        for (var i = 0; i < 4; i++)
            tracker.ObserveSend(10_488 + i * 500);

        var boundary = tracker.GetBoundaryMs(12_000).ShouldNotBeNull();
        (boundary % 500).ShouldBe(488);
    }

    [Fact]
    public void FrameLateSendsUseUpperEnvelope()
    {
        // Real log: sends alternate 56/72 (one 60 fps frame apart); boundary is the later one.
        var tracker = new SyncGridTracker();
        long[] sends = [349_072, 349_556, 350_056, 350_572, 351_072, 351_556];
        foreach (var send in sends)
            tracker.ObserveSend(send);

        var boundary = tracker.GetBoundaryMs(351_600).ShouldNotBeNull();
        (boundary % 500).ShouldBe(72);
    }

    [Fact]
    public void EnvelopeHandlesWrapAroundThePacketPeriod()
    {
        // Phases 488 then 4 (= 504): the later boundary wraps past 500.
        var tracker = new SyncGridTracker();
        tracker.ObserveSend(10_488);
        tracker.ObserveSend(11_004);
        tracker.ObserveSend(11_488);

        var boundary = tracker.GetBoundaryMs(11_500).ShouldNotBeNull();
        (boundary % 500).ShouldBe(4);
    }

    [Fact]
    public void GapStartsNewSessionWithFreshPhase()
    {
        var tracker = new SyncGridTracker();
        tracker.ObserveSend(10_488);
        tracker.ObserveSend(10_988);
        var first = tracker.SessionId;

        tracker.ObserveSend(14_004); // > 750 ms of silence: new session
        tracker.ObserveSend(14_504);

        tracker.SessionId.ShouldBe(first + 1);
        (tracker.GetBoundaryMs(14_600).ShouldNotBeNull() % 500).ShouldBe(4);
        tracker.SendsInSession.ShouldBe(2);
    }

    [Fact]
    public void SessionStartsOnePacketBeforeTheFirstSend()
    {
        var tracker = new SyncGridTracker();
        tracker.GetSessionStartMs(1000).ShouldBeNull();

        tracker.ObserveSend(10_450);
        tracker.ObserveSend(10_966); // a frame late
        tracker.GetSessionStartMs(11_000).ShouldBe(9_958);
        tracker.GetSessionStartMs(12_000).ShouldBeNull();
    }

    [Fact]
    public void SessionExpiresAfterSilence()
    {
        var tracker = new SyncGridTracker();
        tracker.ObserveSend(10_000);

        tracker.GetBoundaryMs(10_700).ShouldNotBeNull();
        tracker.GetBoundaryMs(10_800).ShouldBeNull();
    }

    [Theory]
    [InlineData(10_488, 0, 38)]
    [InlineData(10_488, 20, 8)]
    [InlineData(10_488, -500, 38)]
    [InlineData(10_003, -10, 43)]
    public void SlotPhaseConvertsAndWraps(long boundary, long offset, int expected)
        => SyncGridTracker.SlotPhase(boundary, offset).ShouldBe(expected);

    [Theory]
    [InlineData(38, 4, -16)]
    [InlineData(4, 38, 16)]
    [InlineData(10, 10, 0)]
    [InlineData(35, 10, 25)]
    [InlineData(10, 36, 24)]
    public void SlotPhaseDeltaFoldsToHalfSlot(int phase, int reference, int expected)
        => SyncGridTracker.SlotPhaseDelta(phase, reference).ShouldBe(expected);

    [Fact]
    public void ASessionOpenedRightAfterTheOneBeforeClosedIsANewOne()
    {
        var tracker = new SyncGridTracker();
        for (var i = 0; i < 6; i++)
            tracker.ObserveSend(10_000 + i * 500, isEmpty: i > 0);
        var id = tracker.SessionId;

        tracker.ObserveSend(13_160);

        tracker.SessionId.ShouldBe(id + 1);
        tracker.GetSessionStartMs(13_200).ShouldBe(12_660);
    }

    [Fact]
    public void ALatePacketAfterAFewEmptyOnesIsTheSameSession()
    {
        var tracker = new SyncGridTracker();
        for (var i = 0; i < 4; i++)
            tracker.ObserveSend(10_000 + i * 500, isEmpty: i > 0);
        var id = tracker.SessionId;

        tracker.ObserveSend(12_160);

        tracker.SessionId.ShouldBe(id);
    }

    /// <summary>Sends of 2026-12-30: taken for a new session, the bard sounded 0.5 s late for a minute.</summary>
    [Fact]
    public void APacketLateByAMomentIsTheSameSessionAndGrid()
    {
        var tracker = new SyncGridTracker();
        foreach (var send in new[] { 88_462, 88_962, 89_463 })
            tracker.ObserveSend(send);
        var id = tracker.SessionId;
        var start = tracker.GetSessionStartMs(89_500).ShouldNotBeNull();

        foreach (var send in new[] { 90_256, 90_472, 90_966, 91_462 })
            tracker.ObserveSend(send);

        tracker.SessionId.ShouldBe(id);
        tracker.GetSessionStartMs(91_500).ShouldNotBeNull().ShouldBe(start, 10);
    }

    [Fact]
    public void ALateFirstPacketMovesTheStartBack()
    {
        var tracker = new SyncGridTracker();
        tracker.ObserveSend(10_280); // due at 10,000
        var id = tracker.SessionId;

        tracker.ObserveSend(10_500);
        tracker.ObserveSend(11_000);

        tracker.SessionId.ShouldBe(id + 1); // said again to the others
        tracker.GetSessionStartMs(11_100).ShouldBe(9_500);
    }
}
