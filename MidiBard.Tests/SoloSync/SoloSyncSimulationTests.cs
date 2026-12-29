using MidiBard.SoloSync;

namespace MidiBard.Tests.SoloSync;

/// <summary>
/// Whole songs on a model of what was measured in game: a session opens at the first key after a silence, a packet leaves
/// every 500 ms, the first one takes 210-660 ms, and a listener hears each note 1000 ms after that arrival plus its slot.
/// </summary>
public class SoloSyncSimulationTests
{
    private const double SongStart = 5000;

    private sealed class Bard : ISoloOutput
    {
        private readonly Random _random;
        private double _lastPressMs = double.MinValue;
        private double _arrivalMs;

        public Bard(uint entity, Random random, IReadOnlyList<SoloNote> notes)
        {
            Entity = entity;
            _random = random;
            Player = new SoloPartPlayer(this);
            Player.Start(notes, SongStart);
        }

        public uint Entity { get; }
        public SoloPartPlayer Player { get; }
        public SoloGridTracker Grid { get; } = new();
        public SoloAnchor? Anchor { get; set; }
        public double Now { get; set; }
        public double SessionStart { get; private set; } = double.MinValue;
        public double NextSend { get; private set; } = double.MaxValue;
        public SoloArrival? Pending { get; set; }

        /// <summary>Song time of each note, when it was heard, and whether its session was measured by then.</summary>
        public List<(double SongMs, double HeardMs, bool Corrected)> Heard { get; } = [];

        public bool Press(in SoloNote note)
        {
            // Closes after 5 empty packets
            if (Now - _lastPressMs > 3000)
            {
                SessionStart = Now - _random.Next(0, 50);
                NextSend = SessionStart + 500;
                // Two groups of delays, as in the recordings, plus the wait for the frame
                _arrivalMs = NextSend + (_random.Next(3) == 0 ? 425 : 230) + _random.Next(-20, 20);
                Pending = new SoloArrival { Entity = Entity, StartMs = SessionStart, ArrivalMs = _arrivalMs, FromListener = true };
            }

            _lastPressMs = Now;
            var slot = Math.Floor((Now - SessionStart) / 50);
            Heard.Add((note.TimeMs, _arrivalMs + 1000 + slot * 50, Alignment(true).SessionStartMs != null));
            return true;
        }

        public void Release(int key) { }

        public void Send()
        {
            if (Now < NextSend)
                return;
            Grid.ObserveSend((long)Now);
            NextSend = Now - _lastPressMs > 3000 ? double.MaxValue : NextSend + 500;
        }

        public SoloAlignment Alignment(bool correct)
        {
            if (!correct)
                return new SoloAlignment(false);
            return Anchor is { } a && Grid.GetSessionStartMs(Now) is { } start && Math.Abs(start - a.StartMs) < 250
                ? new SoloAlignment(true, start, SoloTiming.GetSlotShift(SongStart, a.ReferenceMs, a.ArrivalMs))
                : new SoloAlignment(true);
        }
    }

    // Every bard hits the same notes; from the third second on, half of them rest for 6 s and come back
    private static List<SoloNote> Notes(int bard)
        => Enumerable.Range(0, 120)
            .Select(i => i * 173.0)
            .Where(t => bard % 2 == 0 || t is < 5000 or > 11_000)
            .Select(t => new SoloNote(t, 100, SoloTiming.GetSlot(t), 12, 2))
            .ToList();

    private static List<Bard> Play(int seed, bool correct, SoloLeadInKind leadIn = SoloLeadInKind.Off)
    {
        var random = new Random(seed);
        var bards = Enumerable.Range(0, 8).Select(i => new Bard((uint)i + 1, random, SoloLeadIn.Prepend(leadIn, Notes(i), 0, 2, (_, _) => 0))).ToList();
        var book = new SoloAnchorBook();
        book.Start(SongStart, _ => false);

        for (var now = SongStart - 4000; now < SongStart + 30_000; now++)
        {
            foreach (var bard in bards)
            {
                bard.Now = now;
                bard.Send();
                bard.Player.Tick(now, bard.Alignment(correct));
                if (bard.Pending is { } arrival && now >= arrival.ArrivalMs)
                {
                    bard.Pending = null;
                    book.Observe(arrival, now);
                }
            }

            foreach (var anchor in book.Decide(now, 1, 8))
                bards.Single(b => b.Entity == anchor.Entity).Anchor = anchor;
        }

        return bards;
    }

    private static List<double> Distances(List<Bard> bards, Func<(double SongMs, double HeardMs, bool Corrected), bool> filter)
        => bards.SelectMany(b => b.Heard).Where(filter)
            .GroupBy(h => h.SongMs)
            .Where(g => g.Count() > 1)
            .Select(g => g.Max(h => h.HeardMs) - g.Min(h => h.HeardMs))
            .ToList();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void CorrectedBardsSoundTogether(int seed)
    {
        var corrected = Distances(Play(seed, correct: true), h => h.Corrected);
        var uncorrected = Distances(Play(seed, correct: false), _ => true);

        corrected.Count.ShouldBeGreaterThan(100);
        // Rounding to slots (25 ms each way) plus arrivals taken as one batch (10 ms)
        corrected.Max().ShouldBeLessThanOrEqualTo(60);
        uncorrected.Max().ShouldBeGreaterThan(150);
    }

    [Theory]
    [InlineData((int)SoloLeadInKind.SingleNote)]
    [InlineData((int)SoloLeadInKind.Riff)]
    public void WithALeadInTheSongStartsCorrected(int leadIn)
    {
        for (var seed = 1; seed <= 5; seed++)
        {
            var bards = Play(seed, correct: true, (SoloLeadInKind)leadIn);

            bards.SelectMany(b => b.Heard).Where(h => h.SongMs is >= 0 and < 5000).ShouldAllBe(h => h.Corrected);
            Distances(bards, h => h.SongMs is >= 0 and < 5000).Max().ShouldBeLessThanOrEqualTo(60);
        }
    }

    [Fact]
    public void NearlyEveryNoteIsPlayedAndCorrected()
    {
        foreach (var bard in Play(1, correct: true))
        {
            var total = bard.Heard.Count + bard.Player.Skipped;
            bard.Player.Skipped.ShouldBeLessThanOrEqualTo(2);
            // Each session: about 1.2 s before it is measured
            bard.Heard.Count(h => !h.Corrected).ShouldBeLessThan(total / 5);
        }
    }
}
