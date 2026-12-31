using MidiBard.BardSync;

namespace MidiBard.Tests.BardSync;

public class SyncPartPlayerTests
{
    private sealed class Output : ISyncOutput
    {
        public List<(double Ms, int Key, bool Down)> Events { get; } = [];
        public double Now { get; set; }

        public bool Press(in SyncNote note)
        {
            Events.Add((Now, note.Key, true));
            return true;
        }

        public void Release(int key) => Events.Add((Now, key, false));
    }

    private readonly Output _output = new();
    private readonly SyncPartPlayer _player;

    public SyncPartPlayerTests() => _player = new SyncPartPlayer(_output);

    private static SyncNote Note(double time, double length, int key) => new(time, length, SyncTiming.GetSlot(time), key, 2);

    private void Run(double from, double to, SyncAlignment alignment = default)
    {
        for (var now = from; now < to; now++)
        {
            _output.Now = now;
            _player.Tick(now, alignment);
        }
    }

    [Fact]
    public void PlaysEachNoteAtItsTimeAndReleasesIt()
    {
        _player.Start([Note(0, 200, 1), Note(500, 5, 2)], 1000);
        Run(900, 2000);

        _output.Events.ShouldBe([(1000, 1, true), (1200, 1, false), (1500, 2, true), (1550, 2, false)]); // held at least one slot
    }

    [Fact]
    public void StartsInTheMiddleWithoutCountingTheEarlierNotes()
    {
        _player.Start(SyncLeadIn.Prepend(SyncLeadInKind.Off, [Note(0, 100, 1), Note(500, 100, 2)], 300, 300, 2, (_, _) => 0), 1000);
        Run(1300, 2000);

        _output.Events.Where(e => e.Down).Select(e => e.Key).ShouldBe([2]);
        _player.Skipped.ShouldBe(0);
    }

    [Theory]
    [InlineData((int)SyncLeadInKind.SingleNote)]
    [InlineData((int)SyncLeadInKind.Riff)]
    public void LeadInComesBeforeThePositionAndKeepsTheSessionOpen(int kind)
    {
        var notes = SyncLeadIn.Prepend((SyncLeadInKind)kind, [Note(0, 100, 1), Note(9900, 100, 2), Note(10_000, 100, 3)], 10_000, 10_000, 24, (_, _) => 70);

        notes[0].TimeMs.ShouldBe(10_070 - SyncLeadIn.GetDurationMs((SyncLeadInKind)kind));
        notes[0].Instrument.ShouldBe(24u);
        notes[^1].Key.ShouldBe(3);
        notes.ShouldNotContain(n => n.Key == 1 || n.Key == 2);
        notes.Zip(notes.Skip(1)).ShouldAllBe(p => p.Second.TimeMs - p.First.TimeMs > 0 && p.Second.TimeMs - p.First.TimeMs < 2500);
    }

    /// <summary>A song that starts with 1.5 s of silence: 2 s before position 0 the sessions closed again before the first note.</summary>
    [Fact]
    public void LeadInWaitsForTheFirstNoteOfASongThatStartsSilent()
    {
        var notes = SyncLeadIn.Prepend(SyncLeadInKind.SingleNote, [Note(1500, 100, 1)], 0, 1500, 2, (_, _) => 0);

        notes.Select(n => n.TimeMs).ShouldBe([-500, 1500]);
    }

    [Fact]
    public void AFreezeSkipsLateNotesAndKeepsTheNextOnesOnTime()
    {
        _player.Start([Note(0, 50, 1), Note(200, 50, 2), Note(1000, 50, 3)], 0);
        Run(0, 100);
        Run(700, 1100);

        _output.Events.Where(e => e.Down).ShouldBe([(0, 1, true), (1000, 3, true)]);
        _player.Skipped.ShouldBe(1);

        _player.Reset();
        _player.Skipped.ShouldBe(0);
    }

    [Fact]
    public void StopReleasesTheKeyHeld()
    {
        _player.Start([Note(0, 5000, 1)], 0);
        Run(0, 100);
        _player.Stop();
        Run(100, 200);

        _output.Events.ShouldBe([(0, 1, true), (100, 1, false)]);
    }

    [Fact]
    public void ANoteThatCouldNotBePlayedIsNotReleased()
    {
        var refusing = new Refusing();
        var player = new SyncPartPlayer(refusing);
        player.Start([Note(0, 10, 1)], 0);
        for (var now = 0; now < 200; now++)
            player.Tick(now, default);

        refusing.Released.ShouldBeFalse();
    }

    private sealed class Refusing : ISyncOutput
    {
        public bool Released { get; private set; }

        public bool Press(in SyncNote note) => false;

        public void Release(int key) => Released = true;
    }
}
