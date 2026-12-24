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
        TrackSetup.Format("12 7f3a2",
            [new("k2f0", 0, 5, null), new("x9a1", 2, 11, -12), new("k2f0", 1, 5, 12)])
            .ShouldBe(["tracks 12 7f3a2 k2f0:i5:1,2t+12 x9a1:i11:3t-12"]);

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

        var text = TrackSetup.Format("1", TrackSetup.GetParts(leader, Config(3), Party, t => t.AssignedCids.FirstOrDefault())).ShouldHaveSingleItem();
        var received = TrackSetup.Parse(text.Split(' ')[1..])!;
        TrackSetup.TryApply(remote, Config(3), received.Parts, remoteParty).ShouldBeTrue();

        remote.Tracks.Select(t => t.Enabled).ShouldBe([true, true, false]);
        remote.Tracks[1].AssignedCids.ShouldBe([2ul]);
        remote.Tracks[1].Instrument.ShouldBe(24u);
        remote.Tracks[1].Transpose.ShouldBe(-12);
    }

    [Fact]
    public void PerformerWithSeveralTracks_SendsOnlyTheFirstInstrument()
    {
        // tracks 2 and 3: overdriven and clean guitar
        var leader = Config(3);
        leader.Tracks[1].AssignedCids = [2];
        leader.Tracks[1].Instrument = 24;
        leader.Tracks[2].AssignedCids = [2];
        leader.Tracks[2].Instrument = 25;
        var byTrackName = Config(3);
        byTrackName.Tracks[1].Instrument = 24;
        byTrackName.Tracks[2].Instrument = 25;

        var parts = TrackSetup.GetParts(leader, byTrackName, Party, t => t.AssignedCids.FirstOrDefault());
        var text = TrackSetup.Format("1", parts).ShouldHaveSingleItem();
        text.ShouldEndWith(":i24:2,3");

        // the further track keeps the instrument of its name, which is its guitar tone
        var remote = Config(3);
        TrackSetup.TryApply(remote, byTrackName, TrackSetup.Parse(text.Split(' ')[1..])!.Parts, Party).ShouldBeTrue();
        remote.Tracks.Select(t => t.Enabled).ShouldBe([false, true, true]);
        remote.Tracks[1].Instrument.ShouldBe(24u);
        remote.Tracks[2].Instrument.ShouldBe(25u);
    }

    [Fact]
    public void Transpose_IsSentOnlyWhenItDiffersFromTheTrackName()
    {
        // the names give +12, +12 and 0; the leader keeps the first, clears the second and sets the third
        var byTrackName = Config(3);
        byTrackName.Tracks[0].Transpose = 12;
        byTrackName.Tracks[1].Transpose = 12;
        var leader = Config(3);
        leader.Tracks[0].Transpose = 12;
        leader.Tracks[2].Transpose = -12;

        var text = TrackSetup.Format("1", TrackSetup.GetParts(leader, byTrackName, Party, _ => 2)).ShouldHaveSingleItem();
        text.ShouldEndWith(":i0:1,2t+0,3t-12");

        // whatever the remote had saved is replaced
        var remote = Config(3);
        remote.Tracks[0].Transpose = -24;
        TrackSetup.TryApply(remote, byTrackName, TrackSetup.Parse(text.Split(' ')[1..])!.Parts, Party).ShouldBeTrue();
        remote.Tracks.Select(t => t.Transpose).ShouldBe([12, 0, -12]);
    }

    [Fact]
    public void GuitarTonesChangedByTheLeader_ReachTheRemote()
    {
        // names: clean, overdriven, muted, muted; the leader changes them to muted, clean, overdriven, muted
        var byTrackName = Config(4);
        var leader = Config(4);
        uint[] names = [25, 24, 26, 26], picked = [26, 25, 24, 26];
        for (var i = 0; i < 4; i++)
        {
            byTrackName.Tracks[i].Instrument = names[i];
            leader.Tracks[i].Instrument = picked[i];
        }

        leader.Tracks[2].Transpose = 12;

        var text = TrackSetup.Format("1", TrackSetup.GetParts(leader, byTrackName, Party, _ => 2)).ShouldHaveSingleItem();
        text.ShouldEndWith(":i26:1,2i25,3i24t+12,4");

        var remote = Config(4);
        TrackSetup.TryApply(remote, byTrackName, TrackSetup.Parse(text.Split(' ')[1..])!.Parts, Party).ShouldBeTrue();
        remote.Tracks.Select(t => t.Instrument).ShouldBe(picked);
    }

    [Fact]
    public void FurtherTracks_WithoutAGuitarEquipped_SendNoInstrument()
    {
        // flute, then a clean guitar the performer cannot switch to
        var leader = Config(2);
        leader.Tracks[0].Instrument = 6;
        leader.Tracks[1].Instrument = 25;

        TrackSetup.Format("1", TrackSetup.GetParts(leader, Config(2), Party, _ => 2)).ShouldHaveSingleItem()
            .ShouldEndWith(":i6:1,2");
    }

    [Fact]
    public void TryApply_AnotherMidi_ChangesNothing()
    {
        var config = Config(1);
        TrackSetup.TryApply(config, Config(1), [new("k2f0", 5, 1, null)], Party).ShouldBeFalse();
        config.Tracks[0].Enabled.ShouldBeTrue();
    }

    [Fact]
    public void LongSetup_IsSplitAndPutTogether()
    {
        var parts = Enumerable.Range(0, 99).Select(i => new TrackPart($"cod{i % 8}", i, 24, -12)).ToList();

        var commands = TrackSetup.Format("150 7f3a2", parts);
        commands.Count.ShouldBeGreaterThan(1);
        commands.ShouldAllBe(c => $"/p mb {c}".Length <= 500);

        var assembler = new TrackSetupAssembler();
        var results = commands.Select(c => assembler.Add(TrackSetup.Parse(c.Split(' ')[1..])!)).ToList();
        results.SkipLast(1).ShouldAllBe(r => r == null);
        results[^1]!.SongNumber.ShouldBe(150);
        results[^1]!.SongHash.ShouldBe("7f3a2");
        results[^1]!.Parts.OrderBy(p => p.Track).ShouldBe(parts);
    }

    [Fact]
    public void Assembler_IgnoresASetupWhoseStartWasMissed()
    {
        var assembler = new TrackSetupAssembler();
        assembler.Add(new TrackSetupMessage(1, null, 2, 2, [])).ShouldBeNull();
        assembler.Add(new TrackSetupMessage(1, null, 1, 1, [])).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("1 nocolon")]
    [InlineData("1 k2f0:")]
    [InlineData("1 k2f0:1,2")]
    [InlineData("1 k2f0:i5:")]
    [InlineData("1 k2f0:i5:0")]
    [InlineData("1 k2f0:i5:1t12")]
    [InlineData("1 p3/2 k2f0:i5:1")]
    public void Parse_RejectsBadText(string text) =>
        TrackSetup.Parse(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ShouldBeNull();

    [Fact]
    public void Parse_NoTracks_IsAnEmptySetup() => TrackSetup.Parse(["4"])!.Parts.ShouldBeEmpty();

    [Fact]
    public void PerformerCode_DependsOnTheWorld() =>
        TrackSetup.PerformerCode("Lead Bard", 10).ShouldNotBe(TrackSetup.PerformerCode("Lead Bard", 11));
}
