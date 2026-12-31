using MidiBard.BardSync;

namespace MidiBard.Tests.BardSync;

public class InstrumentSwitchPlannerTests
{
    private const uint Harp = 1, Piano = 2;

    private static (List<int> Played, List<InstrumentSwitch> Switches) Plan(params (double, double, uint)[] notes)
        => InstrumentSwitchPlanner.Plan(notes, 1500);

    [Fact]
    public void NothingIsLostWhenTheGapIsLongEnough()
    {
        var (played, switches) = Plan((0, 200, Piano), (500, 200, Piano), (5000, 200, Harp), (9000, 200, Piano));

        played.ShouldBe([0, 1, 2, 3]);
        switches.ShouldBe([new InstrumentSwitch(2700, Harp), new InstrumentSwitch(7200, Piano)]);
    }

    [Fact]
    public void AShortGapStartsTheChangeJustInTime()
    {
        // A long note is cut rather than losing one
        var (played, switches) = Plan((0, 3000, Piano), (3000, 200, Harp));

        played.ShouldBe([0, 1]);
        switches.ShouldBe([new InstrumentSwitch(InstrumentSwitchPlanner.HeardMs, Harp)]);
    }

    [Fact]
    public void WithRoomTheNextInstrumentIsReadyEarly()
        => Plan((0, 200, Piano), (3300, 200, Harp)).Switches.ShouldBe([new InstrumentSwitch(3300 - 1500 - InstrumentSwitchPlanner.SpareMs, Harp)]);

    [Fact]
    public void WhenTheGapIsTooShortTheFewestNotesAreLost()
    {
        // Dropping one piano note is enough
        Plan((0, 100, Piano), (300, 100, Piano), (1000, 100, Piano), (3500, 100, Harp), (3700, 100, Harp), (3900, 100, Harp))
            .Played.ShouldBe([0, 1, 3, 4, 5]);
    }

    [Fact]
    public void TracksThatSoundTogetherKeepTheBiggerOne()
    {
        var notes = Enumerable.Range(0, 50).SelectMany(i => new[] { (i * 200.0, 100.0, Piano), (i * 200.0 + 50, 100.0, Harp) }).Append((9999, 100, Harp)).ToArray();

        var (played, switches) = Plan(notes);

        played.ShouldAllBe(i => notes[i].Item3 == Harp);
        played.Count.ShouldBe(51);
        switches.ShouldBeEmpty();
    }

    [Fact]
    public void GuitarTonesNeedNoChange()
    {
        var (played, switches) = Plan((0, 100, 24), (100, 100, 26), (200, 100, 28));

        played.Count.ShouldBe(3);
        switches.ShouldBeEmpty();
    }

    [Fact]
    public void EveryPlanCanBePlayedAndIsTheBest()
    {
        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var time = 0.0;
            var notes = Enumerable.Range(0, 11)
                .Select(_ => (TimeMs: time += random.Next(0, 2000), LengthMs: 100.0, Instrument: (uint)random.Next(1, 4)))
                .ToArray();

            var played = InstrumentSwitchPlanner.Plan(notes, 1500).Played;

            IsPlayable(notes, played).ShouldBeTrue();
            var best = Enumerable.Range(0, 1 << notes.Length)
                .Select(set => Enumerable.Range(0, notes.Length).Where(i => (set >> i & 1) == 1).ToList())
                .Where(set => IsPlayable(notes, set))
                .Max(set => set.Count);
            played.Count.ShouldBe(best);
        }
    }

    private static bool IsPlayable((double TimeMs, double LengthMs, uint Instrument)[] notes, List<int> played)
        => played.Zip(played.Skip(1)).All(p => notes[p.First].Instrument == notes[p.Second].Instrument
            || notes[p.Second].TimeMs - notes[p.First].TimeMs >= 1500 + InstrumentSwitchPlanner.HeardMs);

    [Fact]
    public void NoNotesNoPlan() => Plan().Played.ShouldBeEmpty();
}
