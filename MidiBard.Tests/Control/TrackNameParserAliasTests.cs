using MidiBard.Control;
using MidiBard.Control.MidiControl.Editing;

namespace MidiBard.Tests.Control;

// TrackNameParser keeps the aliases in static state: run these alone so other tests never see them.
[CollectionDefinition(nameof(TrackNameParserAliasTests), DisableParallelization = true)]
public sealed class TrackNameParserAliasCollection;

[Collection(nameof(TrackNameParserAliasTests))]
public sealed class TrackNameParserAliasTests : IDisposable
{
    public TrackNameParserAliasTests()
    {
        var aliases = TrackNameParser.CreateDefaultAliases();
        aliases[PerformInstruments.Harp] = ["Pluck Lead"];
        aliases[PerformInstruments.Lute] = ["琵琶"];
        TrackNameParser.SetAliases(aliases);
    }

    public void Dispose() => TrackNameParser.SetAliases(null);

    [Theory]
    [InlineData("Kick", PerformInstruments.BassDrum)]
    [InlineData("Kick +1", PerformInstruments.BassDrum)]
    [InlineData("Clean", GuitarInstruments.Clean)]
    [InlineData("Power Chords -1", GuitarInstruments.PowerChords)]
    [InlineData("PowerChords", GuitarInstruments.PowerChords)]
    [InlineData("Pluck Lead", PerformInstruments.Harp)]
    [InlineData("PluckLead 2", PerformInstruments.Harp)]
    [InlineData("琵琶 +1", PerformInstruments.Lute)]
    public void AliasesSwitchTheInstrument(string trackName, uint instrumentId)
    {
        TrackNameParser.GetInstrumentId(trackName).ShouldBe(instrumentId);
    }

    [Theory]
    [InlineData("Bass Drums", true)]
    [InlineData("Sax +1", true)]
    [InlineData("Flute b", false)]
    [InlineData("Flute", false)]
    [InlineData("Clean Flute", false)]
    [InlineData("Melody", false)]
    public void TellsWhenTheInstrumentComesFromAnAlias(string trackName, bool fromAlias)
    {
        TrackNameParser.IsInstrumentFromAlias(trackName).ShouldBe(fromAlias);
    }

    [Theory]
    [InlineData("Power Ballad Piano", PerformInstruments.Piano)]
    [InlineData("Clean Flute", PerformInstruments.Flute)]
    [InlineData("Kick Snare Drum", PerformInstruments.SnareDrum)]
    public void BuiltInNamesWinOverAliases(string trackName, uint instrumentId)
    {
        TrackNameParser.GetInstrumentId(trackName).ShouldBe(instrumentId);
    }

    [Fact]
    public void AliasesAreWholeWords()
    {
        TrackNameParser.GetInstrumentId("Kicker").ShouldBeNull();
        TrackNameParser.GetInstrumentId("Pluck").ShouldBeNull();
    }

    [Fact]
    public void WithoutAliasesOnlyTheFixedNamesWork()
    {
        TrackNameParser.SetAliases(new Dictionary<uint, List<string>>());

        TrackNameParser.GetInstrumentId("Kick").ShouldBeNull();
        TrackNameParser.GetInstrumentId("Bass Drums").ShouldBeNull();
        TrackNameParser.GetInstrumentId("Bass Drum").ShouldBe(PerformInstruments.BassDrum);
        TrackNameParser.GetInstrumentId("Program").ShouldBe(GuitarInstruments.Overdriven);
    }

    [Fact]
    public void NullAliasesMeanTheDefaults()
    {
        TrackNameParser.SetAliases(null);

        TrackNameParser.GetInstrumentId("Kick").ShouldBe(PerformInstruments.BassDrum);
        TrackNameParser.GetInstrumentId("Bass Drums").ShouldBe(PerformInstruments.BassDrum);
    }

    [Theory]
    [InlineData("Clean Sax", GuitarInstruments.Clean)]
    [InlineData("Sax Clean", PerformInstruments.Saxophone)]
    [InlineData("Kick Snare", PerformInstruments.BassDrum)]
    public void BetweenAliasesTheFirstOneWins(string trackName, uint instrumentId)
    {
        TrackNameParser.GetInstrumentId(trackName).ShouldBe(instrumentId);
    }

    [Theory]
    [InlineData("钢琴", PerformInstruments.Piano)]
    [InlineData("小军鼓", PerformInstruments.SnareDrum)]
    [InlineData("军鼓", PerformInstruments.SnareDrum)]
    [InlineData("清音 +1", GuitarInstruments.Clean)]
    [InlineData("鲁特琴", PerformInstruments.Lute)]
    [InlineData("萨克斯管 -1", PerformInstruments.Saxophone)]
    [InlineData("电吉他：重力和弦", GuitarInstruments.PowerChords)]
    [InlineData("电吉他：特殊奏法", GuitarInstruments.Special)]
    [InlineData("低音提琴", PerformInstruments.DoubleBass)]
    public void ChineseNamesWorkOnceAdded(string trackName, uint instrumentId)
    {
        TrackNameParser.SetAliases(null);
        TrackNameParser.GetInstrumentId(trackName).ShouldBeNull();

        var aliases = TrackNameParser.CreateDefaultAliases();
        foreach (var (id, names) in TrackNameParser.CreateChineseAliases())
            aliases[id] = [.. aliases.GetValueOrDefault(id) ?? [], .. names];
        TrackNameParser.SetAliases(aliases);

        TrackNameParser.GetInstrumentId(trackName).ShouldBe(instrumentId);
    }

    [Fact]
    public void ClientLanguageNamesAreFixedNames()
    {
        try
        {
            TrackNameParser.SetClientNames([(PerformInstruments.Harp, "Harfe"), (PerformInstruments.Piano, "Piano"), (PerformInstruments.Lute, "リュート")]);

            TrackNameParser.GetInstrumentId("Harfe +1").ShouldBe(PerformInstruments.Harp);
            TrackNameParser.GetInstrumentId("リュート").ShouldBe(PerformInstruments.Lute);
            TrackNameParser.GetClientName(PerformInstruments.Harp).ShouldBe("Harfe");
            TrackNameParser.GetClientName(PerformInstruments.Piano).ShouldBeNull();
            TrackNameParser.CheckAlias("Harfe", PerformInstruments.Harp, TrackNameParser.CreateDefaultAliases(), out _)
                .ShouldBe(TrackNameAliasProblem.BuiltIn);
        }
        finally
        {
            TrackNameParser.SetClientNames([]);
        }
    }

    [Theory]
    [InlineData("Kicks", PerformInstruments.BassDrum, TrackNameAliasProblem.None)]
    [InlineData("  ", PerformInstruments.BassDrum, TrackNameAliasProblem.Empty)]
    [InlineData("123", PerformInstruments.BassDrum, TrackNameAliasProblem.Empty)]
    [InlineData("Bass Drum", PerformInstruments.BassDrum, TrackNameAliasProblem.BuiltIn)]
    [InlineData("ElectricGuitarSpecial", GuitarInstruments.Special, TrackNameAliasProblem.BuiltIn)]
    [InlineData("kick", PerformInstruments.BassDrum, TrackNameAliasProblem.Duplicate)]
    [InlineData("KICK", PerformInstruments.Piano, TrackNameAliasProblem.Taken)]
    [InlineData("power chords", GuitarInstruments.Clean, TrackNameAliasProblem.Taken)]
    public void CheckAlias(string alias, uint instrumentId, TrackNameAliasProblem expected)
    {
        TrackNameParser.CheckAlias(alias, instrumentId, TrackNameParser.CreateDefaultAliases(), out var owner)
            .ShouldBe(expected);
        if (expected == TrackNameAliasProblem.Taken)
            owner.ShouldNotBe(instrumentId);
    }

    [Theory]
    [InlineData("BassDrum", PerformInstruments.BassDrum)]
    [InlineData("Electric Guitar: Clean", GuitarInstruments.Clean)]
    [InlineData("DoubleBass", PerformInstruments.DoubleBass)]
    [InlineData("Piano RH", null)]
    [InlineData("Kick", null)]
    public void BuiltInInstrumentOfAName(string name, uint? instrumentId)
    {
        TrackNameParser.GetBuiltInInstrumentId(name).ShouldBe(instrumentId);
    }

    [Fact]
    public void EditorResolvesTrackNamesLikePlaybackAndKeepsTheOctave()
    {
        var maps = MidiForgeMapDefaults.CreateDefaultSettings();

        MidiForgeMapDefaults.TryResolveInstrumentTrackNameAlias(maps, "Clean Lead +1", out var clean).ShouldBeTrue();
        clean.ShouldBe("ElectricGuitarClean+1");
        MidiForgeMapDefaults.TryResolveInstrumentTrackNameAlias(maps, "Bass Drums", out var bassDrum).ShouldBeTrue();
        bassDrum.ShouldBe("BassDrum");
        MidiForgeMapDefaults.TryResolveInstrumentTrackNameAlias(maps, "Piano Left Hand -1", out var piano).ShouldBeTrue();
        piano.ShouldBe("Piano-1");
        MidiForgeMapDefaults.TryResolveInstrumentTrackNameAlias(maps, "Program: ElectricGuitar", out _).ShouldBeFalse();
        MidiForgeMapDefaults.TryResolveInstrumentTrackNameAlias(maps, "Melody", out _).ShouldBeFalse();
    }

    [Fact]
    public void LegacyMapAliasesMoveOutOfTheMaps()
    {
        var maps = MidiForgeMapDefaults.CreateDefaultSettings();
        maps.InstrumentMaps.Single(map => map.TrackName == "BassDrum").TrackNameAliases = ["Bass Drum", "BassDrum", "Kick", "Kick Drum"];
        maps.InstrumentMaps.Single(map => map.TrackName == "ElectricGuitarClean").TrackNameAliases =
            ["Electric Guitar Clean", "ElectricGuitarClean", "Clean"];
        maps.InstrumentMaps.Single(map => map.TrackName == "Piano").TrackNameAliases = ["Piano", "Keys"];

        var aliases = MidiForgeMapDefaults.TakeLegacyTrackNameAliases(maps);

        aliases.ShouldNotBeNull();
        aliases[PerformInstruments.BassDrum].ShouldBe(["Kick", "Kick Drum"]);
        aliases[GuitarInstruments.Clean].ShouldBe(["Clean"]);
        aliases[PerformInstruments.Piano].ShouldBe(["Keys"]);
        maps.InstrumentMaps.ShouldAllBe(map => map.TrackNameAliases == null);
        MidiForgeMapDefaults.TakeLegacyTrackNameAliases(maps).ShouldBeNull();
    }
}
