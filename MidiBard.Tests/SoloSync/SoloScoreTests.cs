using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.SoloSync;
using MidiBard.Tests.Infrastructure;

namespace MidiBard.Tests.SoloSync;

public class SoloScoreTests
{
    private const uint Piano = 2;

    // 500 ticks = one beat of 500 ms: a tick is a millisecond
    private static MidiFile File(params (string Name, (long Time, long Length, int Note)[] Notes)[] tracks)
    {
        DalamudTestSetup.Initialize();
        var chunks = tracks.Select(t =>
        {
            var chunk = new TrackChunk(new SequenceTrackNameEvent(t.Name));
            chunk.AddObjects(t.Notes.Select(n => new Note((SevenBitNumber)n.Note, n.Length, n.Time)));
            return chunk;
        });
        return new MidiFile(chunks) { TimeDivision = new TicksPerQuarterNoteTimeDivision(500) };
    }

    private static List<SoloNote> Compile(MidiFile file, SoloSongSettings settings, Func<uint, int, int>? compensation = null, params SoloTrack[] part)
        => new SoloScore(file, settings).Compile(part.Length > 0 ? part : [new SoloTrack { Index = 0, Instrument = Piano }], compensation ?? ((_, _) => 0));

    [Fact]
    public void TracksWithoutNotesAreNotCounted()
    {
        var score = new SoloScore(File(("Conductor", []), ("Piano", [(0, 100, 60)]), ("Harp", [(1000, 500, 60), (0, 1, 61)])), new SoloSongSettings());

        score.Tracks.Select(t => (t.Index, t.Name, t.NoteCount)).ShouldBe([(0, "Piano", 1), (1, "Harp", 2)]);
        score.DurationMs.ShouldBe(1500, 0.01);
    }

    [Fact]
    public void SpeedChangesTimesAndLengths()
    {
        var note = Compile(File(("a", [(1000, 500, 60)])), new SoloSongSettings { Speed = 2 }).ShouldHaveSingleItem();

        note.TimeMs.ShouldBe(500, 0.01);
        note.LengthMs.ShouldBe(250, 0.01);
        note.Slot.ShouldBe(10);
        note.Key.ShouldBe(12);
    }

    [Fact]
    public void TransposesAddUpAndNotesOutOfRangeWrapOrDrop()
    {
        var file = () => File(("a", [(0, 100, 60), (500, 100, 36)]));
        var track = new SoloTrack { Index = 0, Instrument = Piano, Transpose = 12 };

        Compile(file(), new SoloSongSettings { Transpose = 1 }, null, track).Select(n => n.Key).ShouldBe([25, 1]);
        Compile(file(), new SoloSongSettings { Transpose = -1 }, null, track).Select(n => n.Key).ShouldBe([23, 11]);
        Compile(file(), new SoloSongSettings { Transpose = -1, AdaptOutOfRange = false }, null, track).Select(n => n.Key).ShouldBe([23]);
    }

    [Fact]
    public void ASecondNoteTakesTheNextSlotAndTheDelayDoesNotPileUp()
    {
        // A chord of three, then a run faster than the slots
        var notes = Compile(File(("a", [(0, 100, 67), (0, 100, 60), (0, 100, 64), (200, 30, 60), (230, 30, 61), (260, 30, 62), (290, 30, 63), (1000, 30, 63)])), new SoloSongSettings());

        notes.Select(n => n.Key).ShouldBe([12, 16, 19, 12, 13, 14, 15, 15]);
        notes.Take(3).Select(n => n.Slot).ShouldBe([0, 1, 1]);
        notes.Select(n => n.Slot).ShouldBeInOrder();
        notes.ShouldAllBe(n => n.Slot - SoloTiming.GetSlot(n.TimeMs) <= 1);
        notes[^1].Slot.ShouldBe(20);
    }

    [Fact]
    public void CompensationDelaysWithoutSwappingNotes()
    {
        var file = () => File(("a", [(0, 100, 60), (10, 100, 61)]));

        Compile(file(), new SoloSongSettings(), (_, key) => key == 12 ? 80 : 20).Select(n => (n.Key, n.TimeMs)).ShouldBe([(12, 80d), (13, 80d)]);
        Compile(file(), new SoloSongSettings { Compensate = false }, (_, _) => 80)[0].TimeMs.ShouldBe(0);
    }

    [Fact]
    public void ABardGetsOnlyTheTracksOfItsFirstInstrument()
    {
        var session = new SoloSession
        {
            Tracks =
            [
                new SoloTrack { Index = 0, Cid = 1, Instrument = 2 },
                new SoloTrack { Index = 1, Cid = 1, Instrument = 1 },
                new SoloTrack { Index = 2, Cid = 1, Instrument = 2 },
                new SoloTrack { Index = 3, Cid = 2, Instrument = 24 },
                new SoloTrack { Index = 4, Cid = 2, Instrument = 26 },
                new SoloTrack { Index = 5, Cid = 0, Instrument = 2 },
            ],
        };

        session.GetPart(1).Select(t => t.Index).ShouldBe([0, 2]);
        session.GetPart(2).Select(t => t.Index).ShouldBe([3, 4]); // guitar tones
        session.GetPart(0).ShouldBeEmpty();
    }
}
