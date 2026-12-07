using MidiBard.Playlist;

namespace MidiBard.Tests.Playlist;

public class LibraryChangeTrackerTests
{
    [Fact]
    public void TakeDue_NothingPending_ReturnsNone()
    {
        new LibraryChangeTracker().TakeDue(10_000).ShouldBe(LibraryChange.None);
    }

    [Fact]
    public void TakeDue_WaitsForTheQuietPeriod_ThenReturnsTheMergedChangesOnce()
    {
        var tracker = new LibraryChangeTracker();
        tracker.Add(LibraryChange.Songs, 1_000);
        tracker.Add(LibraryChange.Tags, 1_050);

        tracker.TakeDue(1_050 + LibraryChangeTracker.QuietPeriodMs - 1).ShouldBe(LibraryChange.None);
        tracker.TakeDue(1_050 + LibraryChangeTracker.QuietPeriodMs).ShouldBe(LibraryChange.Songs | LibraryChange.Tags);
        tracker.TakeDue(5_000).ShouldBe(LibraryChange.None);
    }

    [Fact]
    public void TakeDue_ContinuousChanges_AreDeliveredAfterTheMaxDelay()
    {
        var tracker = new LibraryChangeTracker();
        for (long now = 0; now < LibraryChangeTracker.MaxDelayMs; now += 50)
        {
            tracker.Add(LibraryChange.Songs, now);
            tracker.TakeDue(now).ShouldBe(LibraryChange.None);
        }

        tracker.TakeDue(LibraryChangeTracker.MaxDelayMs).ShouldBe(LibraryChange.Songs);
    }

    [Fact]
    public void Add_None_DoesNotStartABatch()
    {
        var tracker = new LibraryChangeTracker();
        tracker.Add(LibraryChange.None, 0);
        tracker.TakeDue(10_000).ShouldBe(LibraryChange.None);
    }
}
