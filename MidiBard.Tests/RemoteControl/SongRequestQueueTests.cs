using System;
using System.Collections.Generic;
using System.Linq;

using MidiBard.RemoteControl;

using Shouldly;

using Xunit;

namespace MidiBard.Tests.RemoteControl;

public class SongRequestQueueTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);

    private static readonly SongRequestOptions Open = new()
    {
        Enabled = true,
        MaxPendingPerRequester = 50,
        MaxPendingPerAddress = 0,
        MaxQueueSize = 500,
        RequestCooldownSeconds = 0,
        SongCooldownMinutes = 0,
    };

    private static int _nextSong = 1;

    private static SongRequestEntry Add(SongRequestQueue queue, string requester)
    {
        var songId = _nextSong++;
        var result = queue.TryAdd(
            new SongRequestSong(songId, "Song " + songId, "", 1000),
            requester,
            requester,
            "addr-" + requester,
            null,
            Open,
            Now);
        result.Accepted.ShouldBeTrue();
        return result.Entry!;
    }

    private static string Order(SongRequestQueue queue)
        => string.Join(" ", queue.Snapshot().Select(entry => entry.RequesterName));

    private static SongRequestQueue Fair()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Fair, votingEnabled: false, votesToPlayNext: 2);
        return queue;
    }

    [Fact]
    public void Fair_interleaves_one_song_per_person_per_round()
    {
        var queue = Fair();
        for (var i = 0; i < 5; i++)
            Add(queue, "A");
        Add(queue, "B");
        Add(queue, "C");
        Add(queue, "D");

        Order(queue).ShouldBe("A B C D A A A A");

        Add(queue, "E");
        Order(queue).ShouldBe("A B C D E A A A A");

        Add(queue, "B");
        Order(queue).ShouldBe("A B C D E A B A A A");
    }

    [Fact]
    public void Fair_counts_the_song_playing_now_as_a_served_round()
    {
        var queue = Fair();
        Add(queue, "A");
        Add(queue, "A");
        queue.TryDequeue(_ => true)!.RequesterName.ShouldBe("A");

        Add(queue, "B");
        Order(queue).ShouldBe("B A");
    }

    [Fact]
    public void Switching_to_fair_rearranges_and_back_to_arrival_restores_request_order()
    {
        var queue = new SongRequestQueue();
        for (var i = 0; i < 3; i++)
            Add(queue, "A");
        Add(queue, "B");
        Add(queue, "C");
        Order(queue).ShouldBe("A A A B C");

        queue.Configure(SongRequestQueueOrder.Fair, false, 2);
        Order(queue).ShouldBe("A B C A A");

        queue.Configure(SongRequestQueueOrder.Arrival, false, 2);
        Order(queue).ShouldBe("A A A B C");
    }

    [Fact]
    public void Random_draws_the_next_request_but_pinned_goes_first()
    {
        var queue = new SongRequestQueue(new Random(1234));
        queue.Configure(SongRequestQueueOrder.Random, false, 2);
        var entries = Enumerable.Range(0, 6).Select(i => Add(queue, "P" + i)).ToArray();

        var pinned = entries[4];
        queue.PinToTop(pinned.RequestId).ShouldBeTrue();
        queue.TryDequeue(_ => true)!.RequestId.ShouldBe(pinned.RequestId);

        var drawn = queue.TryDequeue(_ => true)!;
        entries.ShouldContain(entry => entry.RequestId == drawn.RequestId);
        queue.Count.ShouldBe(4);
    }

    [Fact]
    public void Most_voted_request_plays_next_once_it_has_enough_votes_and_votes_reset()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Arrival, votingEnabled: true, votesToPlayNext: 2);
        var first = Add(queue, "A");
        Add(queue, "B");
        var third = Add(queue, "C");

        queue.Vote(third.RequestId, "voter-1").ShouldBe(SongRequestVoteResult.Voted);
        queue.Snapshot()[0].RequestId.ShouldBe(first.RequestId); // one vote is not enough

        queue.Vote(third.RequestId, "voter-2").ShouldBe(SongRequestVoteResult.Voted);
        queue.Snapshot()[0].RequestId.ShouldBe(third.RequestId);
        queue.VoteCounts()[third.RequestId].ShouldBe(2);

        queue.TryDequeue(_ => true)!.RequestId.ShouldBe(third.RequestId);
        queue.VoteCounts().ShouldBeEmpty();
        queue.VoteOf("voter-1").ShouldBeNull();
        queue.Snapshot()[0].RequestId.ShouldBe(first.RequestId);
    }

    [Fact]
    public void One_vote_per_person_moves_or_takes_it_back()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Arrival, true, 2);
        var a = Add(queue, "A");
        var b = Add(queue, "B");

        queue.Vote(a.RequestId, "v").ShouldBe(SongRequestVoteResult.Voted);
        queue.Vote(b.RequestId, "v").ShouldBe(SongRequestVoteResult.Voted);
        queue.VoteOf("v").ShouldBe(b.RequestId);
        queue.VoteCounts().ContainsKey(a.RequestId).ShouldBeFalse();

        queue.Vote(b.RequestId, "v").ShouldBe(SongRequestVoteResult.Unvoted);
        queue.VoteOf("v").ShouldBeNull();
    }

    [Fact]
    public void Nobody_votes_for_their_own_request()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Arrival, true, 2);
        var a = Add(queue, "A");

        queue.Vote(a.RequestId, "A").ShouldBe(SongRequestVoteResult.OwnRequest);
        queue.VoteOf("A").ShouldBeNull();
        queue.VoteCounts().ShouldBeEmpty();
    }

    [Fact]
    public void Voting_off_refuses_votes_and_turning_it_off_drops_them()
    {
        var queue = new SongRequestQueue();
        var a = Add(queue, "A");
        queue.Vote(a.RequestId, "v").ShouldBe(SongRequestVoteResult.Disabled);

        queue.Configure(SongRequestQueueOrder.Arrival, true, 2);
        queue.Vote(a.RequestId, "v").ShouldBe(SongRequestVoteResult.Voted);
        queue.Configure(SongRequestQueueOrder.Arrival, false, 2);
        queue.VoteCounts().ShouldBeEmpty();
    }

    [Fact]
    public void Pinned_request_goes_before_the_vote_leader()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Arrival, true, 2);
        Add(queue, "A");
        var voted = Add(queue, "B");
        queue.Vote(voted.RequestId, "v1");
        queue.Vote(voted.RequestId, "v2");

        var performer = queue.AddByPerformer(new SongRequestSong(9000, "Mine", "", 1000), "Performer", null, Now, atTop: true);
        performer.Accepted.ShouldBeTrue();

        var order = queue.Snapshot();
        order[0].RequestId.ShouldBe(performer.Entry!.RequestId);
        order[1].RequestId.ShouldBe(voted.RequestId);
    }

    [Fact]
    public void Performer_add_to_top_moves_an_already_queued_song()
    {
        var queue = new SongRequestQueue();
        Add(queue, "A");
        var second = Add(queue, "B");

        queue.AddByPerformer(second.Song, "Performer", null, Now).Accepted.ShouldBeFalse();
        var result = queue.AddByPerformer(second.Song, "Performer", null, Now, atTop: true);

        result.Accepted.ShouldBeTrue();
        queue.Snapshot()[0].RequestId.ShouldBe(second.RequestId);
        queue.Snapshot()[0].Pinned.ShouldBeTrue();
    }

    [Fact]
    public void Move_to_index_zero_pins_and_elsewhere_unpins()
    {
        var queue = new SongRequestQueue();
        Add(queue, "A");
        var b = Add(queue, "B");

        queue.Move(b.RequestId, 0);
        queue.Snapshot()[0].Pinned.ShouldBeTrue();

        queue.Move(b.RequestId, 1);
        queue.Snapshot()[1].RequestId.ShouldBe(b.RequestId);
        queue.Snapshot()[1].Pinned.ShouldBeFalse();
    }

    [Fact]
    public void MoveOwn_swaps_only_with_the_requesters_own_requests()
    {
        var queue = new SongRequestQueue();
        var a1 = Add(queue, "A");
        Add(queue, "B");
        var a2 = Add(queue, "A");

        queue.MoveOwn(a2.RequestId, "A", -1).ShouldBeTrue();
        queue.Snapshot().Select(entry => entry.RequestId).ShouldBe(new[] { a2.RequestId, queue.Snapshot()[1].RequestId, a1.RequestId });
        Order(queue).ShouldBe("A B A");

        queue.MoveOwn(a2.RequestId, "A", -1).ShouldBeFalse(); // already first of their own
        queue.MoveOwn(a2.RequestId, "B", 1).ShouldBeFalse();  // not theirs
    }

    [Fact]
    public void Reset_drops_requests_votes_and_cooldowns_but_keeps_counting_ids()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Arrival, true, 2);
        var a = Add(queue, "A");
        queue.Vote(a.RequestId, "v");
        queue.MarkPlayed(a.Song.SongId, Now);

        queue.Reset();

        queue.Count.ShouldBe(0);
        queue.VoteCounts().ShouldBeEmpty();
        queue.SongCooldowns(new SongRequestOptions { SongCooldownMinutes = 30 }, Now).ShouldBeEmpty();
        Add(queue, "B").RequestId.ShouldBeGreaterThan(a.RequestId);
    }

    [Fact]
    public void Exported_state_round_trips_through_the_saved_document()
    {
        var queue = new SongRequestQueue();
        queue.Configure(SongRequestQueueOrder.Arrival, true, 2);
        var a = Add(queue, "A");
        var b = Add(queue, "B");
        queue.PinToTop(b.RequestId);
        queue.Vote(a.RequestId, "v");
        queue.MarkPlayed(1234, Now);

        var document = SongRequestStateDocument.From("42", queue.ExportState(), Now);

        var restored = new SongRequestQueue();
        restored.Configure(SongRequestQueueOrder.Arrival, true, 2);
        var library = new[] { a.Song, b.Song, new SongRequestSong(1234, "Played", "", 1000) }
            .ToDictionary(song => song.SongId);
        restored.ImportState(document.ToState(songId => library.GetValueOrDefault(songId)));

        restored.Snapshot().Select(entry => entry.RequestId).ShouldBe(new[] { b.RequestId, a.RequestId });
        restored.Snapshot()[0].Pinned.ShouldBeTrue();
        restored.Snapshot()[1].RequestedAtUtc.ShouldBe(Now);
        restored.VoteOf("v").ShouldBe(a.RequestId);
        restored.SongCooldowns(new SongRequestOptions { SongCooldownMinutes = 30 }, Now).Single().SongId.ShouldBe(1234);
        Add(restored, "C").RequestId.ShouldBeGreaterThan(b.RequestId);
    }

    [Fact]
    public void Restore_drops_requests_whose_song_left_the_library()
    {
        var queue = new SongRequestQueue();
        var kept = Add(queue, "A");
        var deleted = Add(queue, "B");
        queue.MarkPlayed(deleted.Song.SongId, Now);

        var document = SongRequestStateDocument.From("42", queue.ExportState(), Now);
        document.Entries.Count.ShouldBe(2);

        var restored = new SongRequestQueue();
        restored.ImportState(document.ToState(songId => songId == kept.Song.SongId ? kept.Song with { Name = "Renamed" } : null));

        restored.Snapshot().Single().RequestId.ShouldBe(kept.RequestId);
        restored.Snapshot().Single().Song.Name.ShouldBe("Renamed");
        restored.SongCooldowns(new SongRequestOptions { SongCooldownMinutes = 30 }, Now).ShouldBeEmpty();
    }

    [Fact]
    public void StateChanged_fires_for_changes_but_not_for_playback_notifications()
    {
        var queue = new SongRequestQueue();
        var raised = 0;
        queue.StateChanged += () => raised++;

        queue.NotifyChanged();
        raised.ShouldBe(0);

        Add(queue, "A");
        raised.ShouldBe(1);
    }

    [Fact]
    public void Attempt_cap_is_per_address()
    {
        var queue = new SongRequestQueue();
        for (var i = 0; i < SongRequestQueue.MaxAttemptsPerAddressPerMinute; i++)
            queue.TryBeginAction("addr", Now, out _).ShouldBeTrue();

        queue.TryBeginAction("addr", Now, out _).ShouldBeFalse();
        queue.TryBeginAction("other", Now, out _).ShouldBeTrue();
    }

    [Fact]
    public void Attempt_cap_stops_flooding_and_refused_attempts_do_not_extend_it()
    {
        var queue = new SongRequestQueue();
        for (var i = 0; i < SongRequestQueue.MaxAttemptsPerAddressPerMinute; i++)
            queue.TryBeginAction("addr", Now, out _).ShouldBeTrue();

        queue.TryBeginAction("addr", Now.AddSeconds(10), out var retryAfter).ShouldBeFalse();
        retryAfter.ShouldBe(50);
        queue.TryBeginAction("addr", Now.AddSeconds(59), out _).ShouldBeFalse();
        queue.TryBeginAction("addr", Now.AddSeconds(60), out _).ShouldBeTrue();
    }
}
