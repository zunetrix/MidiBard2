using MidiBard.Managers;
using MidiBard.Tests.Infrastructure;

namespace MidiBard.Tests.Managers;

public class TrackAssignmentRulesTests
{
    public TrackAssignmentRulesTests() => DalamudTestSetup.Initialize();

    private static readonly List<EnsembleMemberConfig> Members =
    [
        new() { Cid = 1, Name = "One" },
        new() { Cid = 2, Name = "Two", LinkedEnsembleMembers = [new EnsembleMember { Cid = 20, Name = "Two's alt" }] },
        new() { Cid = 3, Name = "Three" },
    ];

    private static ulong[] Apply(TrackAssignmentConfig config, ulong[] present, params string[] names)
    {
        var tracks = names.Select((name, i) => new DbTrack { Index = i, Name = name }).ToList();
        var cids = new ulong[tracks.Count];
        MidiFileConfigManager.ApplyRules(tracks, Members, config, present.Contains, cids);
        return cids;
    }

    private static TrackAssignmentConfig ByLetter() => new()
    {
        Enabled = true,
        AssignUnmatchedTracksSequentially = false,
        CaptureRules = [new TrackAssignmentRule { Pattern = @"\s([a-z])$" }],
    };

    [Fact]
    public void AGroupGivesSeveralTracksToOneCharacter()
        => Apply(ByLetter(), [1, 2, 3], "Piano a", "Harp b", "Lute a", "Drums").ShouldBe([1ul, 2, 1, 0]);

    [Fact]
    public void ALinkedCharacterStandsInAndAnAbsentOneGetsNothing()
        => Apply(ByLetter(), [1, 20], "Piano a", "Harp b", "Lute c").ShouldBe([1ul, 20, 0]);

    [Fact]
    public void CompactSkipsAbsentMembers()
    {
        var config = ByLetter();
        config.CompactAbsentMembers = true;

        Apply(config, [1, 3], "Piano a", "Harp b", "Lute a").ShouldBe([1ul, 3, 1]);
    }
}
