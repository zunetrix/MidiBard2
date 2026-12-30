using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control;
using MidiBard.Control.SoloInstruments;

namespace MidiBard.Tests.Control.SoloInstruments;

public class SoloInstrumentPlanTests
{
    private const uint Harp = PerformInstruments.Harp;
    private const uint Piano = PerformInstruments.Piano;
    private const uint Clarinet = PerformInstruments.Clarinet;

    // 500 ticks = one beat of 500 ms: a tick is a millisecond
    private static readonly TempoMap Tempo = TempoMap.Create(new TicksPerQuarterNoteTimeDivision(500));

    private static TrackChunk Track(params (long Time, int Note)[] notes)
    {
        var chunk = new TrackChunk();
        chunk.AddObjects(notes.Select(n => new Note((SevenBitNumber)n.Note, 100, n.Time)));
        return chunk;
    }

    private static TrackChunk Programs(params (long Time, int Channel, int Program)[] changes)
    {
        var chunk = new TrackChunk();
        chunk.AddObjects(changes.Select(c => new TimedEvent(new ProgramChangeEvent((SevenBitNumber)c.Program) { Channel = (FourBitNumber)c.Channel }, c.Time)));
        return chunk;
    }

    private static uint Resolve(SevenBitNumber program) => (int)program switch { 46 => Harp, 71 => Clarinet, _ => 0 };

    private static SoloInstrumentPlan Plan(TrackChunk[] chunks, double speed = 1, params uint[] instruments)
        => new(SoloInstrumentPlans.GetNotes(chunks, instruments.Select((instrument, i) => (i, 0, instrument, (ProgramInstruments?)null)), Tempo, speed,
            (note, transpose) => TrackInfo.TranslateNoteNumber(note + transpose)));

    [Fact]
    public void ChangesInTheRestBetweenTwoTracks()
    {
        var plan = Plan([Track((0, 60), (1000, 62)), Track((8000, 60))], 1, Piano, Harp);

        plan.LeftOut.ShouldBe(0);
        plan.InstrumentAt(0).ShouldBe(Piano);
        plan.InstrumentAt(8000).ShouldBe(Harp);
        var change = plan.Switches.ShouldHaveSingleItem();
        change.AtMs.ShouldBeInRange(1000 + 1450, 8000 - 1500);
        plan.TryGetInstrument(0, 1000, 62, out var first).ShouldBeTrue();
        first.ShouldBe(Piano);
        plan.TryGetInstrument(1, 8000, 60, out var second).ShouldBeTrue();
        second.ShouldBe(Harp);
    }

    [Fact]
    public void NotesWithNoTimeForAChangeAreLeftOut()
    {
        var plan = Plan([Track((0, 60), (500, 62), (1000, 64)), Track((700, 60))], 1, Piano, Harp);

        plan.LeftOut.ShouldBe(1);
        plan.Switches.ShouldBeEmpty();
        plan.TryGetInstrument(1, 700, 60, out _).ShouldBeFalse();
        plan.TryGetInstrument(0, 1000, 64, out _).ShouldBeTrue();
    }

    [Fact]
    public void AFasterSongHasLessTimeForAChange()
    {
        TrackChunk[] chunks = [Track((0, 60), (500, 60)), Track((4500, 60))];

        Plan(chunks, 1, Piano, Harp).LeftOut.ShouldBe(0);
        Plan(chunks, 2, Piano, Harp).LeftOut.ShouldBe(1);
    }

    [Fact]
    public void ATrackWithNoInstrumentPlaysWithTheOneHeld()
    {
        var plan = Plan([Track((0, 60)), Track((100, 62))], 1, Piano, 0);

        plan.LeftOut.ShouldBe(0);
        plan.TryGetInstrument(1, 100, 62, out var instrument).ShouldBeTrue();
        instrument.ShouldBe(0u);
        Plan([Track((0, 60))], 1, 0).InstrumentAt(0).ShouldBe(0u);
    }

    [Fact]
    public void NotesOutOfRangeDoNotTakeTheInstrument()
        => Plan([Track((0, 60)), Track((9000, 20))], 1, Piano, Harp).Switches.ShouldBeEmpty();

    [Fact]
    public void AProgramChangeCountsFromItsTimeOnItsChannel()
    {
        var programs = new ProgramInstruments(Programs((1000, 0, 46), (3000, 0, 71)), Resolve);

        programs.GetInstrument(0, 999, Piano).ShouldBe(Piano);
        programs.GetInstrument(0, 1000, Piano).ShouldBe(Harp);
        programs.GetInstrument(0, 5000, Piano).ShouldBe(Clarinet);
        programs.GetInstrument(1, 5000, Piano).ShouldBe(Piano);
    }

    [Fact]
    public void OnlyTheTracksWithProgramsFollowThem()
    {
        var chunk = Track((0, 60), (8000, 62));
        chunk.AddObjects([new TimedEvent(new ProgramChangeEvent((SevenBitNumber)46), 7000)]);
        var programs = new ProgramInstruments(chunk, Resolve);

        SoloInstrumentPlans.GetNotes([chunk], [(0, 0, Piano, programs)], Tempo, 1, (n, t) => n + t - 48).Select(n => n.Instrument).ShouldBe([Piano, Harp]);
        SoloInstrumentPlans.GetNotes([chunk], [(0, 0, Clarinet, null)], Tempo, 1, (n, t) => n + t - 48).Select(n => n.Instrument).ShouldBe([Clarinet, Clarinet]);
    }

    [Fact]
    public void ListsEachInstrumentOnceInTimeOrder()
        => new ProgramInstruments(Programs((3000, 1, 46), (0, 0, 71), (5000, 0, 90), (6000, 0, 71)), Resolve).Instruments.ShouldBe([Clarinet, Harp]);

    [Fact]
    public void AnUnknownProgramAndDrumsKeepTheTracksInstrument()
    {
        var programs = new ProgramInstruments(Programs((0, 0, 46), (1000, 0, 90), (0, 9, 46)), Resolve);

        programs.GetInstrument(0, 1000, Piano).ShouldBe(Piano);
        programs.GetInstrument(0, 0, PerformInstruments.SnareDrum).ShouldBe(PerformInstruments.SnareDrum);
        programs.GetInstrument(9, 0, Piano).ShouldBe(Piano);
    }
}
