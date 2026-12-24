using MidiBard.LiveInput;

namespace MidiBard.Tests.LiveInput;

public class LiveChordEngineTests
{
    private readonly List<LiveChordOutput> _output = new();

    private static LiveRoutingPreset Preset(LiveChordMode mode, int slots = 1)
    {
        var preset = new LiveRoutingPreset();
        for (var i = 0; i < slots; i++)
            preset.Slots.Add(new LiveSlot { Cid = (ulong)i + 1, Chords = mode });
        return preset;
    }

    private static LiveChordEngine Engine(LiveRoutingPreset preset, ulong offline = 0) =>
        new(preset, note => note - 48, cid => cid != offline);

    private void Press(LiveChordEngine engine, double at, params int[] notes)
    {
        foreach (var note in notes)
            engine.Press(note, 0, 100, at++, _output);
    }

    // the outputs up to `at`, as "slot:+note" / "slot:-note"
    private string[] Until(LiveChordEngine engine, double at)
    {
        engine.Advance(at, _output);
        var result = _output.Select(o => $"{o.Slot}:{(o.IsOn ? '+' : '-')}{o.Note}").ToArray();
        _output.Clear();
        return result;
    }

    [Fact]
    public void ArpeggioPlaysLowToHighWhateverTheKeyOrder()
    {
        var engine = Engine(Preset(LiveChordMode.Arpeggio));
        Press(engine, 0, 67, 60, 64);

        Until(engine, 20).ShouldBeEmpty();
        Until(engine, 30).ShouldBe(["0:+60", "0:+64", "0:+67"]);
    }

    [Fact]
    public void ArpeggioLimitKeepsLowestAndHighest()
    {
        var engine = Engine(Preset(LiveChordMode.Arpeggio));
        Press(engine, 0, 60, 64, 67, 71, 74);

        Until(engine, 100).ShouldBe(["0:+60", "0:+67", "0:+74"]);
    }

    [Fact]
    public void ArpeggioReleasesOnlyTheHeldNote()
    {
        var engine = Engine(Preset(LiveChordMode.Arpeggio));
        Press(engine, 0, 60, 64);
        Until(engine, 50);

        engine.Release(60, 0, 100, _output);
        Until(engine, 100).ShouldBeEmpty();
        engine.Release(64, 0, 110, _output);
        Until(engine, 110).ShouldBe(["0:-64"]);
    }

    [Fact]
    public void LegatoOverlapIsNotAChord()
    {
        var engine = Engine(Preset(LiveChordMode.Arpeggio));
        Press(engine, 0, 64);
        Until(engine, 90).ShouldBe(["0:+64"]);
        Press(engine, 90, 60);
        Until(engine, 120).ShouldBe(["0:+60"]);

        engine.Release(64, 0, 130, _output); // late finger: the new note goes on
        Until(engine, 130).ShouldBeEmpty();
    }

    [Fact]
    public void DetectionTimeIsConfigurable()
    {
        var preset = Preset(LiveChordMode.Arpeggio);
        preset.Chords.GapMs = 50;
        preset.Chords.MaxMs = 100;
        var engine = Engine(preset);
        Press(engine, 0, 64);
        Press(engine, 45, 60);

        Until(engine, 94).ShouldBeEmpty();
        Until(engine, 95).ShouldBe(["0:+60", "0:+64"]);
    }

    [Fact]
    public void ChordClosesAfterItsLongestTime()
    {
        var engine = Engine(Preset(LiveChordMode.Arpeggio));
        foreach (var i in Enumerable.Range(0, 4))
            Press(engine, i * 18, 60 + i);
        Until(engine, 59).ShouldBeEmpty();
        Press(engine, 80, 70);

        Until(engine, 80).ShouldBe(["0:+60", "0:+61", "0:+63"]);
        Until(engine, 105).ShouldBe(["0:+70"]);
    }

    [Fact]
    public void KeyTappedWithinTheWindowIsPlayedWithItsLength()
    {
        var engine = Engine(Preset(LiveChordMode.Arpeggio));
        Press(engine, 0, 60);
        engine.Release(60, 0, 22, _output);

        Until(engine, 25).ShouldBe(["0:+60"]);
        Until(engine, 46).ShouldBeEmpty();
        Until(engine, 47).ShouldBe(["0:-60"]);
    }

    [Fact]
    public void SplitGivesOneNotePerPartAndDropsTheRest()
    {
        var engine = Engine(Preset(LiveChordMode.Split, 3));
        Press(engine, 0, 60, 64, 67, 71, 74);

        Until(engine, 100).ShouldBe(["0:+74", "1:+67", "2:+60"]);
        engine.Release(64, 0, 110, _output);
        engine.Release(67, 0, 110, _output);
        Until(engine, 110).ShouldBe(["1:-67"]);
    }

    [Fact]
    public void SplitLegatoStaysOnItsPart()
    {
        var engine = Engine(Preset(LiveChordMode.Split, 2));
        Press(engine, 0, 64);
        Until(engine, 90).ShouldBe(["0:+64"]);
        Press(engine, 90, 67);
        Until(engine, 120).ShouldBe(["0:+67"]);
    }

    [Fact]
    public void SplitMelodyOverAHeldBassUsesAnotherPart()
    {
        var engine = Engine(Preset(LiveChordMode.Split, 2));
        Press(engine, 0, 48);
        Until(engine, 90).ShouldBe(["0:+48"]);
        Press(engine, 90, 72);
        Until(engine, 120).ShouldBe(["1:+72"]);
        Press(engine, 200, 74); // both parts sound: the melody gives way, not the bass
        Until(engine, 230).ShouldBe(["1:+74"]);
    }

    [Fact]
    public void SplitSkipsCharactersNotRunning()
    {
        var engine = Engine(Preset(LiveChordMode.Split, 3), offline: 1);
        Press(engine, 0, 60, 64, 67);

        Until(engine, 100).ShouldBe(["1:+67", "2:+60"]);
    }

    [Fact]
    public void SplitKeepsChannelsApart()
    {
        var preset = Preset(LiveChordMode.Split, 2);
        preset.Slots[0].ChannelMask = 1 << 0;
        preset.Slots[1].ChannelMask = 1 << 1;
        var engine = Engine(preset);
        engine.Press(60, 0, 100, 0, _output);
        engine.Press(64, 1, 100, 1, _output);

        Until(engine, 50).ShouldBe(["0:+60", "1:+64"]);
    }

    [Fact]
    public void NotesOnTheSameGameKeyCountOnce()
    {
        var engine = new LiveChordEngine(Preset(LiveChordMode.Split, 3), note => note % 12, _ => true);
        Press(engine, 0, 60, 64, 72);

        Until(engine, 50).ShouldBe(["0:+72", "1:+64"]);
    }

    [Fact]
    public void ResetReleasesSoundingNotesAndForgetsWaitingOnes()
    {
        var engine = Engine(Preset(LiveChordMode.Split, 2));
        Press(engine, 0, 60);
        Until(engine, 50);
        Press(engine, 60, 72);

        engine.Reset(_output);
        Until(engine, 200).ShouldBe(["0:-60"]);
    }

    [Fact]
    public void PlainRoutingLeavesChordSlotsToTheEngine()
    {
        var preset = Preset(LiveChordMode.Split);
        var on = new Melanchall.DryWetMidi.Core.NoteOnEvent((Melanchall.DryWetMidi.Common.SevenBitNumber)60, (Melanchall.DryWetMidi.Common.SevenBitNumber)100);

        LiveRouter.RoutePacket(preset, 1, on, LiveRouter.AnySlot).ShouldBeEmpty();
        LiveRouter.RoutePacket(preset, 1, on, 0).Count.ShouldBe(1);
        LiveRouter.RoutePacket(preset, 2, on, 0).ShouldBeEmpty();
    }
}
