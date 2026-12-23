using MidiBard.Managers;
using MidiBard.PartySync;

using ZuneCommon.Game.Party;

namespace MidiBard.Tests.PartySync;

public class TrackSetupTests
{
    private static readonly PartySnapshot Party = new(
        [
            new PartyMember(1, "Lead Bard", 10, "Odin", 23, 90, true),
            new PartyMember(2, "Remote Bard", 11, "Shiva", 23, 90, false),
        ],
        localContentId: 1, leaderContentId: 1, partyId: 1, isCrossWorld: false);

    private static MidiFileConfig Config(int tracks) => new()
    {
        Tracks = Enumerable.Range(0, tracks).Select(i => new DbTrack { Index = i, Name = $"t{i}" }).ToList(),
    };

    [Fact]
    public void Format_IsTheDocumentedText() =>
        TrackSetup.Format(12,
            [new("k2f0", 0, 5, 0), new("x9a1", 2, 11, -12), new("k2f0", 1, 5, 12)])
            .ShouldBe(["tracks 12 k2f0:1i5,2i5t+12 x9a1:3i11t-12"]);

    [Fact]
    public void LeaderSetup_ReachesTheRemoteThroughChatText()
    {
        var leader = Config(3);
        leader.Tracks[0].AssignedCids = [1];
        leader.Tracks[0].Instrument = 3;
        leader.Tracks[1].AssignedCids = [2];
        leader.Tracks[1].Instrument = 24;
        leader.Tracks[1].Transpose = -12;
        leader.Tracks[2].AssignedCids = [2];
        leader.Tracks[2].Enabled = false;

        // the remote had another assignment, and lists the party in another order
        var remote = Config(3);
        remote.Tracks[2].AssignedCids = [2];
        var remoteParty = new PartySnapshot(Party.Members.Reverse().ToArray(), 2, 1, 1, false);

        var text = TrackSetup.Format(1, TrackSetup.GetParts(leader, Party, t => t.AssignedCids.FirstOrDefault())).ShouldHaveSingleItem();
        var received = TrackSetup.Parse(text.Split(' ')[1..])!;
        TrackSetup.TryApply(remote, received.Parts, remoteParty).ShouldBeTrue();

        remote.Tracks.Select(t => t.Enabled).ShouldBe([true, true, false]);
        remote.Tracks[1].AssignedCids.ShouldBe([2ul]);
        remote.Tracks[1].Instrument.ShouldBe(24u);
        remote.Tracks[1].Transpose.ShouldBe(-12);
    }

    [Fact]
    public void TryApply_AnotherMidi_ChangesNothing()
    {
        var config = Config(1);
        TrackSetup.TryApply(config, [new("k2f0", 5, 1, 0)], Party).ShouldBeFalse();
        config.Tracks[0].Enabled.ShouldBeTrue();
    }

    [Fact]
    public void LongSetup_IsSplitAndPutTogether()
    {
        var parts = Enumerable.Range(0, 99).Select(i => new TrackPart($"cod{i % 8}", i, 24, -12)).ToList();

        var commands = TrackSetup.Format(150, parts);
        commands.Count.ShouldBeGreaterThan(1);
        commands.ShouldAllBe(c => $"/p mb {c}".Length <= 500);

        var assembler = new TrackSetupAssembler();
        var results = commands.Select(c => assembler.Add(TrackSetup.Parse(c.Split(' ')[1..])!)).ToList();
        results.SkipLast(1).ShouldAllBe(r => r == null);
        results[^1]!.SongNumber.ShouldBe(150);
        results[^1]!.Parts.OrderBy(p => p.Track).ShouldBe(parts);
    }

    [Fact]
    public void Assembler_IgnoresASetupWhoseStartWasMissed()
    {
        var assembler = new TrackSetupAssembler();
        assembler.Add(new TrackSetupMessage(1, 2, 2, [])).ShouldBeNull();
        assembler.Add(new TrackSetupMessage(1, 1, 1, [])).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("1 nocolon")]
    [InlineData("1 k2f0:")]
    [InlineData("1 k2f0:0i5")]
    [InlineData("1 k2f0:1i5t12")]
    [InlineData("1 p3/2 k2f0:1i5")]
    public void Parse_RejectsBadText(string text) =>
        TrackSetup.Parse(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ShouldBeNull();

    [Fact]
    public void Parse_NoTracks_IsAnEmptySetup() => TrackSetup.Parse(["4"])!.Parts.ShouldBeEmpty();

    [Fact]
    public void PerformerCode_DependsOnTheWorld() =>
        TrackSetup.PerformerCode("Lead Bard", 10).ShouldNotBe(TrackSetup.PerformerCode("Lead Bard", 11));
}
