using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

namespace MidiBard.Tests.UI.Windows.PianoRoll;

public class PianoRollAnalysisTests
{
    private static TimedEvent Program(long tick, byte program, byte channel = 0)
        => new(new ProgramChangeEvent((SevenBitNumber)program) { Channel = (FourBitNumber)channel }, tick);

    private static TimedEvent Note(long tick)
        => new(new NoteOnEvent((SevenBitNumber)60, (SevenBitNumber)100), tick);

    private static TrackChunk Track(params TimedEvent[] events) => events.ToTrackChunk();

    [Fact]
    public void ProgramsBeforeTheFirstNoteAreNotChanges()
        => PianoRollProgramChanges.Find(Track(Program(0, 24), Program(50, 29), Note(100))).ShouldBeEmpty();

    [Fact]
    public void ProgramOnTheTickOfTheFirstNoteIsNotAChange()
        => PianoRollProgramChanges.Find(Track(Note(100), Program(100, 29))).ShouldBeEmpty();

    [Fact]
    public void OnlyProgramsThatDifferAreChanges()
        => PianoRollProgramChanges.Find(Track(Program(0, 24), Note(10), Program(20, 24), Program(30, 29), Program(40, 29), Program(50, 24)))
            .ShouldBe([(30L, (byte)29), (50L, (byte)24)]);

    [Fact]
    public void ChannelsHaveTheirOwnProgram()
        => PianoRollProgramChanges.Find(Track(Program(0, 24), Program(0, 29, 1), Note(10), Program(20, 29, 1), Program(30, 29)))
            .ShouldBe([(30L, (byte)29)]);

    [Fact]
    public void AProgramAfterTheFirstNoteIsAChangeEvenIfItIsTheFirstOne()
        => PianoRollProgramChanges.Find(Track(Note(10), Program(20, 29))).ShouldBe([(20L, (byte)29)]);

    private static PianoRollNoteCounts Count(TrackDisplayState track)
    {
        var counts = new PianoRollNoteCounts();
        counts.Add(track);
        return counts;
    }

    private static TrackDisplayState Notes(string name, params int[] notes) => new()
    {
        TrackInfo = new TrackInfo { TrackName = name },
        Notes = notes.Select(n => (0.0, 1.0, n)).ToArray(),
    };

    [Fact]
    public void NotesAreCountedAroundTheView()
    {
        var counts = Count(Notes("Harp", 40, 40, 47, 60, 84, 85, 100));

        counts.Range.ShouldBe((40, 100));
        counts.OutOfRange.ShouldBe(5);
        counts.CountAbove(84).ShouldBe(2);
        counts.NextAbove(84).ShouldBe(85);
        counts.CountBelow(48).ShouldBe(3);
        counts.NextBelow(48).ShouldBe(47);
        counts.NextAbove(100).ShouldBeNull();
        counts.CountAbove(127).ShouldBe(0);
        counts.CountBelow(-3).ShouldBe(0);
    }

    [Fact]
    public void NotesAreCountedAsShown()
    {
        var track = Notes("Harp+1", 36);
        track.UseTrackNameTranspose = true;
        Count(track).Range.ShouldBe((48, 48));

        track.UseTrackNameTranspose = false;
        Count(track).OutOfRange.ShouldBe(1);
        track.UseAutoAdapt = true;
        Count(track).OutOfRange.ShouldBe(0);
    }
}
