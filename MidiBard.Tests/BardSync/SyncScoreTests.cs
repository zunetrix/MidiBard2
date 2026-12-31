using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.BardSync;
using MidiBard.Tests.Infrastructure;

namespace MidiBard.Tests.BardSync;

public class SyncScoreTests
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

    private static List<SyncNote> Compile(MidiFile file, SyncSongSettings settings, Func<uint, int, int>? compensation = null, params SyncTrack[] part)
        => new SyncScore(file, settings).Compile(part.Length > 0 ? part : [new SyncTrack { Index = 0, Instrument = Piano }], compensation ?? ((_, _) => 0)).Notes.ToList();

    [Fact]
    public void TracksWithoutNotesAreNotCounted()
    {
        var score = new SyncScore(File(("Conductor", []), ("Piano", [(0, 100, 60)]), ("Harp", [(1000, 500, 60), (0, 1, 61)])), new SyncSongSettings());

        score.Tracks.Select(t => (t.Index, t.Name, t.NoteCount)).ShouldBe([(0, "Piano", 1), (1, "Harp", 2)]);
        score.DurationMs.ShouldBe(1500, 0.01);
    }

    [Fact]
    public void TheFirstNoteIsOfTheTracksSomeonePlays()
    {
        var score = new SyncScore(File(("Nobody", [(100, 100, 60)]), ("Piano", [(1500, 100, 60), (4000, 100, 60)])), new SyncSongSettings());
        SyncTrack[] tracks = [new() { Index = 0, Instrument = Piano }, new() { Index = 1, Cid = 5, Instrument = Piano }];

        score.GetFirstNoteMs(tracks, 0).ShouldBe(1500, 0.01);
        score.GetFirstNoteMs(tracks, 2000).ShouldBe(4000, 0.01);
        score.GetFirstNoteMs(tracks, 9000).ShouldBe(9000);
    }

    [Fact]
    public void SpeedChangesTimesAndLengths()
    {
        var note = Compile(File(("a", [(1000, 500, 60)])), new SyncSongSettings { Speed = 2 }).ShouldHaveSingleItem();

        note.TimeMs.ShouldBe(500, 0.01);
        note.LengthMs.ShouldBe(250, 0.01);
        note.Slot.ShouldBe(10);
        note.Key.ShouldBe(12);
    }

    [Fact]
    public void TransposesAddUpAndNotesOutOfRangeWrapOrDrop()
    {
        var file = () => File(("a", [(0, 100, 60), (500, 100, 36)]));
        var track = new SyncTrack { Index = 0, Instrument = Piano, Transpose = 12 };

        Compile(file(), new SyncSongSettings { Transpose = 1 }, null, track).Select(n => n.Key).ShouldBe([25, 1]);
        Compile(file(), new SyncSongSettings { Transpose = -1 }, null, track).Select(n => n.Key).ShouldBe([23, 11]);
        Compile(file(), new SyncSongSettings { Transpose = -1, AdaptOutOfRange = false }, null, track).Select(n => n.Key).ShouldBe([23]);
    }

    [Fact]
    public void ASecondNoteTakesTheNextSlotAndTheDelayDoesNotPileUp()
    {
        // A chord of three, then a run faster than the slots
        var notes = Compile(File(("a", [(0, 100, 67), (0, 100, 60), (0, 100, 64), (200, 30, 60), (230, 30, 61), (260, 30, 62), (290, 30, 63), (1000, 30, 63)])), new SyncSongSettings());

        notes.Select(n => n.Key).ShouldBe([12, 16, 19, 12, 13, 14, 15, 15]);
        notes.Take(3).Select(n => n.Slot).ShouldBe([0, 1, 1]);
        notes.Select(n => n.Slot).ShouldBeInOrder();
        notes.ShouldAllBe(n => n.Slot - SyncTiming.GetSlot(n.TimeMs) <= 1);
        notes[^1].Slot.ShouldBe(20);
    }

    [Fact]
    public void CompensationDelaysWithoutSwappingNotes()
    {
        var file = () => File(("a", [(0, 100, 60), (10, 100, 61)]));

        Compile(file(), new SyncSongSettings(), (_, key) => key == 12 ? 80 : 20).Select(n => (n.Key, n.TimeMs)).ShouldBe([(12, 80d), (13, 80d)]);
        Compile(file(), new SyncSongSettings { Compensate = false }, (_, _) => 80)[0].TimeMs.ShouldBe(0);
    }

    [Fact]
    public void ABardWithTwoInstrumentsChangesBetweenThem()
    {
        var score = new SyncScore(File(("Piano a", [(0, 100, 60)]), ("Harp a", [(8000, 100, 62)]), ("No instrument", [(0, 1, 60)])), new SyncSongSettings { SwitchMs = 1500 });

        var part = score.Compile(
            [new SyncTrack { Index = 0, Instrument = 2 }, new SyncTrack { Index = 1, Instrument = 1 }, new SyncTrack { Index = 2 }], (_, _) => 0);

        part.Notes.Select(n => n.Instrument).ShouldBe([2u, 1u]);
        part.Unplayable.ShouldBe(1);
        part.InstrumentAt(-1000).ShouldBe(2u);
        part.InstrumentAt(2099).ShouldBe(2u); // the last note rings out for the listeners first
        part.InstrumentAt(2101).ShouldBe(1u);
        part.CountSwitches(2099).ShouldBe(0);
        part.CountSwitches(2101).ShouldBe(1);
        SyncPart.Empty.InstrumentAt(0).ShouldBe(0u);
    }
}
