using Shouldly;

using ZuneCommon.Game.Party;

namespace MidiBard.Tests.Common.Party;

/// <summary>ZuneCommon.Game.Party: snapshot queries and the change computed between two snapshots.</summary>
public class PartySnapshotTests
{
    private static PartyMember Member(ulong cid, string name, bool leader = false, uint world = 40, string worldName = "Gilgamesh")
        => new(cid, name, world, worldName, 23, 100, leader);

    private static PartySnapshot Party(ulong local, params PartyMember[] members)
        => new(members, local, members.FirstOrDefault(m => m.IsLeader).ContentId, 1, false);

    [Fact]
    public void EmptyIsNotAParty()
    {
        PartySnapshot.Empty.IsInParty.ShouldBeFalse();
        PartySnapshot.Empty.IsPartyLeader.ShouldBeFalse();
        PartySnapshot.Empty.Leader.ShouldBeNull();
        PartySnapshot.Empty.Contains(0).ShouldBeFalse();
    }

    [Fact]
    public void OneMemberIsNotAParty()
    {
        var party = Party(1, Member(1, "Solo", leader: true));
        party.IsInParty.ShouldBeFalse();
        party.IsPartyLeader.ShouldBeFalse();
    }

    [Fact]
    public void PartyLeaderAndLookups()
    {
        var party = Party(1, Member(1, "Leader", leader: true), Member(2, "Bard"));

        party.IsInParty.ShouldBeTrue();
        party.IsPartyLeader.ShouldBeTrue();
        party.MemberCids.ShouldBe([1UL, 2UL]);
        party.Contains(2).ShouldBeTrue();
        party.Contains(3).ShouldBeFalse();
        party.TryGet(2, out var bard).ShouldBeTrue();
        bard.NameAndWorld.ShouldBe("Bard·Gilgamesh");
        party.TryFind("Bard", 0, out _).ShouldBeTrue();
        party.TryFind("Bard", 41, out _).ShouldBeFalse();
        party.Local!.Value.Name.ShouldBe("Leader");
    }

    [Fact]
    public void MemberIsNotPartyLeader()
    {
        var party = Party(2, Member(1, "Leader", leader: true), Member(2, "Bard"));
        party.IsPartyLeader.ShouldBeFalse();
        party.Leader!.Value.ContentId.ShouldBe(1UL);
    }

    [Fact]
    public void NameAndWorldWithoutWorld()
    {
        Member(1, "Name", worldName: "").NameAndWorld.ShouldBe("Name");
    }

    [Fact]
    public void ChangeListsJoinedLeftAndLeader()
    {
        var before = Party(1, Member(1, "A", leader: true), Member(2, "B"));
        var after = Party(1, Member(1, "A"), Member(3, "C", leader: true));

        var change = new PartyChange(before, after);

        change.Joined.Select(m => m.ContentId).ShouldBe([3UL]);
        change.Left.Select(m => m.ContentId).ShouldBe([2UL]);
        change.LeaderChanged.ShouldBeTrue();
        change.MembersChanged.ShouldBeTrue();
    }

    [Fact]
    public void LeavingThePartyLeavesEveryone()
    {
        var before = Party(1, Member(1, "A", leader: true), Member(2, "B"));
        var change = new PartyChange(before, PartySnapshot.Empty);

        change.Left.Count.ShouldBe(2);
        change.Joined.ShouldBeEmpty();
    }

    [Fact]
    public void SameAsComparesMembersAndLeader()
    {
        var a = Party(1, Member(1, "A", leader: true), Member(2, "B"));

        a.SameAs(Party(1, Member(1, "A", leader: true), Member(2, "B"))).ShouldBeTrue();
        a.SameAs(Party(1, Member(1, "A"), Member(2, "B", leader: true))).ShouldBeFalse();
        a.SameAs(Party(1, Member(1, "A", leader: true), Member(3, "C"))).ShouldBeFalse();
        a.SameAs(Party(2, Member(1, "A", leader: true), Member(2, "B"))).ShouldBeFalse();
        a.SameAs(PartySnapshot.Empty).ShouldBeFalse();
        PartySnapshot.Empty.SameAs(new PartySnapshot([], 0, 0, 0, false)).ShouldBeTrue();
    }
}
