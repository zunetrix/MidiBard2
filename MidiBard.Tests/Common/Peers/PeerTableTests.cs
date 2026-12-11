using Shouldly;

using ZuneCommon.Peers;

namespace MidiBard.Tests.Common.Peers;

/// <summary>ZuneCommon.Peers: status rules of the peer table (no heartbeat by default, ping on demand).</summary>
public class PeerTableTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static PeerPresence Presence(string id, ulong cid, string name = "") =>
        new() { InstanceId = id, ContentId = cid, Name = name.Length > 0 ? name : id };

    private static PeerTable TableWithRemote(out string remote)
    {
        var table = new PeerTable("local");
        table.SetLocal(Presence("local", 1), T0);
        remote = "remote";
        table.Record(remote, Presence(remote, 2), T0);
        return table;
    }

    private static Peer Get(PeerTable table, string id) => table.Snapshot.Single(p => p.InstanceId == id);

    [Fact]
    public void WithoutHeartbeatAPeerStaysOnlineUntilGoodbye()
    {
        var table = TableWithRemote(out var remote);

        table.Sweep(T0.AddHours(1), TimeSpan.Zero);
        Get(table, remote).IsOnline.ShouldBeTrue();

        table.Remove(remote);
        table.Snapshot.Select(p => p.InstanceId).ShouldBe(["local"]);
    }

    [Fact]
    public void UnansweredPingMakesStaleThenRemoves()
    {
        var table = TableWithRemote(out var remote);
        table.PingSent(1, "", T0);
        Get(table, remote).PingPending.ShouldBeTrue();
        table.NeedsSweep.ShouldBeTrue();

        table.Sweep(T0 + PeerTable.PingTimeout - TimeSpan.FromMilliseconds(1), TimeSpan.Zero);
        Get(table, remote).IsOnline.ShouldBeTrue();

        var staleAt = T0 + PeerTable.PingTimeout + TimeSpan.FromSeconds(1);
        table.Sweep(staleAt, TimeSpan.Zero);
        Get(table, remote).Status.ShouldBe(PeerStatus.Stale);

        table.Sweep(staleAt + PeerTable.StaleRemoveAfter + TimeSpan.FromSeconds(1), TimeSpan.Zero);
        table.Snapshot.Any(p => p.InstanceId == remote).ShouldBeFalse();
        table.NeedsSweep.ShouldBeFalse();
    }

    [Fact]
    public void PongMeasuresRoundTripAndClearsThePing()
    {
        var table = TableWithRemote(out var remote);
        table.PingSent(7, "", T0);

        table.Pong(remote, 7, Presence(remote, 2), T0.AddMilliseconds(40));

        var peer = Get(table, remote);
        peer.PingPending.ShouldBeFalse();
        peer.RoundTrip.ShouldBe(TimeSpan.FromMilliseconds(40));
    }

    [Fact]
    public void PongForAnOlderPingHasNoRoundTrip()
    {
        var table = TableWithRemote(out var remote);
        table.PingSent(2, "", T0);

        table.Pong(remote, 1, Presence(remote, 2), T0.AddMilliseconds(40));

        Get(table, remote).RoundTrip.ShouldBeNull();
    }

    [Fact]
    public void StaleComesBackOnAnyMessage()
    {
        var table = TableWithRemote(out var remote);
        table.PingSent(1, "", T0);
        table.Sweep(T0.AddSeconds(10), TimeSpan.Zero);
        Get(table, remote).Status.ShouldBe(PeerStatus.Stale);

        table.Record(remote, Presence(remote, 2), T0.AddSeconds(11));
        Get(table, remote).IsOnline.ShouldBeTrue();
    }

    [Fact]
    public void TargetedPingMarksOnlyTheTarget()
    {
        var table = TableWithRemote(out var remote);
        table.Record("other", Presence("other", 3), T0);

        table.PingSent(1, "other", T0);

        Get(table, remote).PingPending.ShouldBeFalse();
        Get(table, "other").PingPending.ShouldBeTrue();
        Get(table, "local").PingPending.ShouldBeFalse();
    }

    [Fact]
    public void HeartbeatTimeoutIsThreeIntervals()
    {
        var table = TableWithRemote(out var remote);
        var interval = TimeSpan.FromSeconds(10);

        table.Sweep(T0.AddSeconds(29), interval);
        Get(table, remote).IsOnline.ShouldBeTrue();

        table.Sweep(T0.AddSeconds(31), interval);
        Get(table, remote).IsOnline.ShouldBeFalse();
    }

    [Fact]
    public void LocalIsNeverStaleNorCleared()
    {
        var table = TableWithRemote(out _);
        table.PingSent(1, "", T0);
        table.Sweep(T0.AddMinutes(5), TimeSpan.FromSeconds(1));
        table.ClearRemote();

        var local = table.Snapshot.Single();
        local.IsLocal.ShouldBeTrue();
        local.IsOnline.ShouldBeTrue();
    }

    [Fact]
    public void SnapshotIsOrderedByContentIdAndChangesOnlyWhenSomethingChanged()
    {
        var table = new PeerTable("local");
        table.SetLocal(Presence("local", 5), T0);
        table.Record("b", Presence("b", 9), T0);
        table.Record("a", Presence("a", 2), T0);

        var first = table.Snapshot;
        first.Select(p => p.ContentId).ShouldBe([2UL, 5UL, 9UL]);

        table.Record("a", Presence("a", 2), T0.AddSeconds(1));
        table.IsChanged.ShouldBeFalse();

        table.Record("a", Presence("a", 2, "Renamed"), T0.AddSeconds(2));
        table.IsChanged.ShouldBeTrue();
        table.Snapshot.ShouldNotBeSameAs(first);
    }

    [Fact]
    public void PresenceComparesPartyMembers()
    {
        var a = new PeerPresence { InstanceId = "x", PartyMemberIds = [1, 2] };
        var b = new PeerPresence { InstanceId = "x", PartyMemberIds = [1, 2] };
        var c = new PeerPresence { InstanceId = "x", PartyMemberIds = [1, 3] };

        a.SameAs(b).ShouldBeTrue();
        a.SameAs(c).ShouldBeFalse();
        a.IsInPartyWith(2).ShouldBeTrue();
        a.IsInPartyWith(0).ShouldBeFalse();
    }
}
