using MidiBard.SoloSync;

namespace MidiBard.Tests.SoloSync;

public class SoloPartPlayerTests
{
    private sealed class Output : ISoloOutput
    {
        public List<(double Ms, int Key, bool Down)> Events { get; } = [];
        public double Now { get; set; }

        public bool Press(in SoloNote note)
        {
            Events.Add((Now, note.Key, true));
            return true;
        }

        public void Release(int key) => Events.Add((Now, key, false));
    }

    private readonly Output _output = new();
    private readonly SoloPartPlayer _player;

    public SoloPartPlayerTests() => _player = new SoloPartPlayer(_output);

    private static SoloNote Note(double time, double length, int key) => new(time, length, SoloTiming.GetSlot(time), key, 2);

    private void Run(double from, double to, SoloAlignment alignment = default)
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
        _player.Start([Note(0, 200, 1), Note(500, 5, 2)], 1000, 0);
        Run(900, 2000);

        _output.Events.ShouldBe([(1000, 1, true), (1200, 1, false), (1500, 2, true), (1550, 2, false)]); // held at least one slot
    }

    [Fact]
    public void StartsInTheMiddleWithoutCountingTheEarlierNotes()
    {
        _player.Start([Note(0, 100, 1), Note(500, 100, 2)], 1000, 300);
        Run(1300, 2000);

        _output.Events.Where(e => e.Down).Select(e => e.Key).ShouldBe([2]);
        _player.Skipped.ShouldBe(0);
    }

    [Fact]
    public void AFreezeSkipsLateNotesAndKeepsTheNextOnesOnTime()
    {
        _player.Start([Note(0, 50, 1), Note(200, 50, 2), Note(1000, 50, 3)], 0, 0);
        Run(0, 100);
        Run(700, 1100);

        _output.Events.Where(e => e.Down).ShouldBe([(0, 1, true), (1000, 3, true)]);
        _player.Skipped.ShouldBe(1);
    }

    [Fact]
    public void StopReleasesTheKeyHeld()
    {
        _player.Start([Note(0, 5000, 1)], 0, 0);
        Run(0, 100);
        _player.Stop();
        Run(100, 200);

        _output.Events.ShouldBe([(0, 1, true), (100, 1, false)]);
    }

    [Fact]
    public void ANoteThatCouldNotBePlayedIsNotReleased()
    {
        var refusing = new Refusing();
        var player = new SoloPartPlayer(refusing);
        player.Start([Note(0, 10, 1)], 0, 0);
        for (var now = 0; now < 200; now++)
            player.Tick(now, default);

        refusing.Released.ShouldBeFalse();
    }

    private sealed class Refusing : ISoloOutput
    {
        public bool Released { get; private set; }

        public bool Press(in SoloNote note) => false;

        public void Release(int key) => Released = true;
    }
}
