using MidiBard.BardSync;

namespace MidiBard.Tests.BardSync;

/// <summary>
/// Whole songs on a model of what was measured in game: a session opens at the first key after a silence, a packet leaves
/// every 500 ms, the first one takes 210-660 ms, and a listener plays the packets one after the other: one that finds
/// nothing left to play (or less than about 30 ms) sounds 1000 ms after it arrived.
/// </summary>
public class BardSyncSimulationTests
{
    private const double SongStart = 5000;

    private sealed class Bard : ISyncOutput
    {
        private readonly Random _random;
        private double _lastPressMs = double.MinValue;
        private double _lastArrivalMs = double.MinValue;
        private double _travelMs;
        private double _soundEndMs = double.MinValue;
        private readonly List<(double SongMs, double SlotMs, bool Corrected)> _packet = [];
        private readonly Queue<(double ArrivalMs, List<(double SongMs, double SlotMs, bool Corrected)> Notes)> _travelling = new();

        public Bard(uint entity, Random random, IReadOnlyList<SyncNote> notes)
        {
            Entity = entity;
            _random = random;
            Player = new SyncPartPlayer(this);
            Player.Start(notes, SongStart);
        }

        public uint Entity { get; }
        public SyncPartPlayer Player { get; }
        public SyncGridTracker Grid { get; } = new();
        public SyncAnchor? Anchor { get; set; }
        public double Now { get; set; }
        public double SessionStart { get; private set; } = double.MinValue;
        public double NextSend { get; private set; } = double.MaxValue;
        public SyncArrivalWatch Listener { get; } = new();
        public int Joined { get; private set; }
        public double FirstArrivalMs { get; private set; }

        /// <summary>Song time of each note, when it was heard, and whether its session was measured by then.</summary>
        public List<(double SongMs, double HeardMs, bool Corrected)> Heard { get; } = [];

        public bool Press(in SyncNote note)
        {
            // Closes after 5 empty packets
            if (NextSend == double.MaxValue)
            {
                SessionStart = Now - _random.Next(0, 50);
                NextSend = SessionStart + 500;
                // Two groups of delays, as in the recordings, plus the wait for the frame
                _travelMs = (_random.Next(3) == 0 ? 425 : 230) + _random.Next(-20, 20);
                _opened = true;
            }

            _lastPressMs = Now;
            _packet.Add((note.TimeMs, Math.Floor((Now - (NextSend - 500)) / 50) * 50, Alignment(true).SessionStartMs != null && Math.Abs(Anchor!.StartMs - SessionStart) < 250));
            return true;
        }

        public void Release(int key) { }

        private bool _opened;

        /// <summary>Sends and receives what is due; returns the opening to announce.</summary>
        public SyncOpening? Send()
        {
            while (_travelling.TryPeek(out var next) && Now >= next.ArrivalMs)
            {
                _travelling.Dequeue();
                if (next.ArrivalMs - _lastArrivalMs > 750)
                    FirstArrivalMs = next.ArrivalMs;
                Listener.Observe(Entity, next.ArrivalMs);
                if (next.ArrivalMs < _soundEndMs && next.Notes.Any(n => n.SlotMs == 0) && _lastArrivalMs < next.ArrivalMs - 750)
                    Joined++;
                _lastArrivalMs = next.ArrivalMs;
                var sound = next.ArrivalMs > _soundEndMs - 30 ? next.ArrivalMs + 1000 : _soundEndMs;
                _soundEndMs = sound + 500;
                Heard.AddRange(next.Notes.Select(n => (n.SongMs, sound + n.SlotMs, n.Corrected)));
            }

            if (Now < NextSend)
                return null;
            Grid.ObserveSend((long)Now, isEmpty: _packet.Count == 0);
            // Later packets come up to 150 ms late
            _travelling.Enqueue((Math.Max(_travelling.LastOrDefault().ArrivalMs, NextSend + _travelMs + (_opened ? 0 : _random.Next(0, 150))), [.. _packet]));
            _packet.Clear();
            NextSend = Now - _lastPressMs > 2500 ? double.MaxValue : NextSend + 500;
            if (!_opened)
                return null;
            _opened = false;
            return new SyncOpening { Entity = Entity, StartMs = Grid.GetSessionStartMs(Now)!.Value };
        }

        public SyncAlignment Alignment(bool correct)
        {
            if (!correct)
                return new SyncAlignment(false);
            return Anchor is { } a && Grid.GetSessionStartMs(Now) is { } start && Math.Abs(start - a.StartMs) < 250
                ? new SyncAlignment(true, start, SyncTiming.GetSlotShift(SongStart, a.ReferenceMs, a.ArrivalMs))
                : new SyncAlignment(true);
        }
    }

    // Every bard hits the same notes; from the third second on, half of them rest for 6 s and come back
    private static List<SyncNote> Notes(int bard)
        => Enumerable.Range(0, 120)
            .Select(i => i * 173.0)
            .Where(t => bard % 2 == 0 || t is < 5000 or > 11_000)
            .Select(t => new SyncNote(t, 100, SyncTiming.GetSlot(t), 12, 2))
            .ToList();

    // The slow part of a real song: rests just long enough to close the session and open another at once
    private static List<SyncNote> NotesWithShortRests(int bard)
        => Enumerable.Range(0, 150)
            .Select(i => i * 173.0)
            .Where(t => bard % 2 == 0 || (t % 11_000) is < 5000 or > 8250)
            .Select(t => new SyncNote(t, 100, SyncTiming.GetSlot(t), 12, 2))
            .ToList();

    private static List<Bard> Play(int seed, bool correct, SyncLeadInKind leadIn = SyncLeadInKind.Off, Func<int, List<SyncNote>>? notes = null, bool followSound = true)
    {
        var random = new Random(seed);
        var bards = Enumerable.Range(0, 8).Select(i => new Bard((uint)i + 1, random, SyncLeadIn.Prepend(leadIn, (notes ?? Notes)(i), 0, 0, 2, (_, _) => 0))).ToList();
        var book = new SyncAnchorBook();
        book.Start(SongStart, _ => false);

        for (var now = SongStart - 4000; now < SongStart + 30_000; now++)
        {
            foreach (var bard in bards)
            {
                bard.Now = now;
                if (bard.Send() is { } opening)
                    bard.Listener.Expect(opening);
                bard.Player.Tick(now, bard.Alignment(correct));
                foreach (var arrival in bard.Listener.Collect(now, isListener: true))
                    book.Observe(followSound ? arrival : arrival with { ArrivalMs = bard.FirstArrivalMs }, now);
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
    [InlineData((int)SyncLeadInKind.SingleNote)]
    [InlineData((int)SyncLeadInKind.Riff)]
    public void WithALeadInTheSongStartsCorrected(int leadIn)
    {
        for (var seed = 1; seed <= 5; seed++)
        {
            var bards = Play(seed, correct: true, (SyncLeadInKind)leadIn);

            bards.SelectMany(b => b.Heard).Where(h => h.SongMs is >= 0 and < 5000).ShouldAllBe(h => h.Corrected);
            Distances(bards, h => h.SongMs is >= 0 and < 5000).Max().ShouldBeLessThanOrEqualTo(60);
        }
    }

    [Fact]
    public void SessionsPutBehindTheOneBeforeAreCorrectedToo()
    {
        var joined = 0;
        var worstByArrival = 0;
        var together = 0;
        var total = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var bards = Play(seed, correct: true, notes: NotesWithShortRests);
            joined += bards.Sum(b => b.Joined);

            // Up to 10 ms more than the other songs: a sound that moved less is not measured again
            var distances = Distances(bards, h => h.Corrected);
            together += distances.Count(d => d <= 70);
            total += distances.Count;
            worstByArrival = Math.Max(worstByArrival, Distances(Play(seed, correct: true, notes: NotesWithShortRests, followSound: false), h => h.Corrected).Count(d => d > 200));
        }

        joined.ShouldBeGreaterThan(5);
        // When the listener runs dry, what was already sent (about a second) sounds late: it can't be helped
        together.ShouldBeGreaterThan((int)(total * 0.98));
        // Going only by the arrival, as before, bards stay far apart
        worstByArrival.ShouldBeGreaterThan(20);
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
