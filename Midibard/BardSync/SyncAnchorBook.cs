using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.BardSync;

/// <summary>
/// Host side of the correction: gathers when each client got the first packet of every opened session and decides one
/// arrival per session. A client that plays nothing hears what the audience hears, so its measure comes first, unless
/// the performers agree on something else (its connection or its game had a problem); without one, their median is used. The server delivers at different instants to each client, so no value fits
/// all of them. A session is decided again when its sound moved, or when a better report came late.
/// </summary>
internal sealed class SyncAnchorBook
{
    /// <summary>Wait after the first report of a session for those of the other clients (up to 200 ms apart were seen).</summary>
    private const double GatherMs = 250;

    /// <summary>Arrivals this close came in the same server batch: they are the same instant, so they round alike.</summary>
    public const double SameBatchMs = 10;

    /// <summary>
    /// Clients that work well get the same packet up to about 200 ms apart: a listener that moves further than this from its
    /// usual distance to the performers is not what the audience hears.
    /// </summary>
    private const double MaxApartMs = 400;

    /// <summary>Sessions that tell how far the listener usually is.</summary>
    private const int DistanceSessions = 16;

    /// <summary>Starts this close are the same session: they are about 3 s apart or more, and the clock of another computer moves a little.</summary>
    public const double SameSessionMs = 100;

    private sealed class Entry(uint entity, double startMs, double firstReportMs)
    {
        public uint Entity { get; } = entity;
        public double StartMs { get; } = startMs;
        public double FirstReportMs { get; } = firstReportMs;

        // The last report of each client
        public Dictionary<uint, double> Listeners { get; } = [];
        public Dictionary<uint, double> Performers { get; } = [];

        // The first reports, before anything went wrong during the session
        public Dictionary<uint, double> FirstListeners { get; } = [];
        public Dictionary<uint, double> FirstPerformers { get; } = [];

        public double? Decided { get; set; }

        /// <summary>What <see cref="Decided"/> was made from, before it was put together with its server batch.</summary>
        public double ReportedMs { get; set; }

        /// <summary>The performer did not get the anchor.</summary>
        public bool SendAgain { get; set; }

        /// <summary>The performer was told to start a new session.</summary>
        public bool Restarted { get; set; }
    }

    // The latest session of each performer
    private readonly Dictionary<uint, Entry> _entries = [];
    private readonly Queue<Entry> _recent = new();
    private double _timeZeroMs;
    private double? _referenceMs;

    /// <summary>
    /// The song starts or goes on. Sessions still open keep their anchors, so the new start has to be a whole number of
    /// slots away from the old one: returns <paramref name="timeZeroMs"/> moved to fit (up to one slot later).
    /// </summary>
    /// <param name="timeZeroMs">When position 0 of the song would be.</param>
    /// <param name="isOpen">Whether a performer still sends packets.</param>
    public double Start(double timeZeroMs, Func<uint, bool> isOpen)
    {
        foreach (var entity in _entries.Keys.Where(e => !isOpen(e)).ToList())
            _entries.Remove(entity);

        if (_entries.Values.All(e => e.Decided == null))
            _referenceMs = null;
        if (_referenceMs != null)
            timeZeroMs = _timeZeroMs + Math.Ceiling((timeZeroMs - _timeZeroMs) / SyncGridTracker.SlotMs) * SyncGridTracker.SlotMs;

        _timeZeroMs = timeZeroMs;
        return timeZeroMs;
    }

    public void Observe(SyncArrival arrival, double nowMs)
    {
        if (!_entries.TryGetValue(arrival.Entity, out var entry) || Math.Abs(entry.StartMs - arrival.StartMs) > SameSessionMs)
        {
            // A late report of a session already replaced
            if (entry != null && arrival.StartMs < entry.StartMs)
                return;
            _entries[arrival.Entity] = entry = new Entry(arrival.Entity, arrival.StartMs, nowMs);
            _recent.Enqueue(entry);
            if (_recent.Count > DistanceSessions)
                _recent.Dequeue();
        }

        (arrival.FromListener ? entry.FirstListeners : entry.FirstPerformers).TryAdd(arrival.Reporter, arrival.ArrivalMs);
        (arrival.FromListener ? entry.Listeners : entry.Performers)[arrival.Reporter] = arrival.ArrivalMs;
    }

    /// <summary>A performer opened a session. When it was decided already, the performer asks for its anchor again.</summary>
    public void Expect(SyncOpening opening)
    {
        if (_entries.TryGetValue(opening.Entity, out var entry) && Math.Abs(entry.StartMs - opening.StartMs) <= SameSessionMs)
            entry.SendAgain = true;
    }

    /// <summary>The sessions that can be decided now, and those that changed or were asked for again.</summary>
    /// <param name="listeners">Clients in the session that play nothing.</param>
    /// <param name="performers">Clients that play.</param>
    public List<SyncAnchor> Decide(double nowMs, int listeners, int performers)
    {
        List<SyncAnchor> anchors = [];
        foreach (var entry in _entries.Values.OrderBy(e => e.StartMs))
        {
            // Nobody gets its own packets
            var complete = listeners > 0 ? entry.Listeners.Count >= listeners : entry.Performers.Count >= performers - 1;
            if (entry.Decided == null && !complete && nowMs - entry.FirstReportMs < GatherMs)
                continue;

            var arrival = GetArrival(entry);
            if (arrival - entry.StartMs > SyncTiming.MaxArrivalMs)
            {
                // One client alone may be the one with the problem
                var confirmed = entry.Listeners.Values.Concat(entry.Performers.Values).Count(a => a - entry.StartMs > SyncTiming.MaxArrivalMs) > 1;
                if (confirmed && (!entry.Restarted || entry.SendAgain))
                {
                    entry.Restarted = true;
                    anchors.Add(new SyncAnchor { Entity = entry.Entity, StartMs = entry.StartMs, ArrivalMs = arrival, Restart = true });
                }

                entry.SendAgain = false;
                continue;
            }

            if (entry.Decided != null && !entry.SendAgain && Math.Abs(arrival - entry.ReportedMs) <= SameBatchMs)
                continue;

            entry.SendAgain = false;
            entry.ReportedMs = arrival;
            if (_entries.Values.FirstOrDefault(e => e != entry && e.Decided is { } d && Math.Abs(d - arrival) <= SameBatchMs) is { } mate)
                arrival = mate.Decided!.Value;
            entry.Decided = arrival;

            // The first batch falls exactly on the song's grid, so only the others have a rounding error
            _referenceMs ??= SyncTiming.ReferenceMs + Math.IEEERemainder(arrival - _timeZeroMs - SyncTiming.ReferenceMs, SyncGridTracker.SlotMs);
            anchors.Add(new SyncAnchor { Entity = entry.Entity, StartMs = entry.StartMs, ArrivalMs = arrival, ReferenceMs = _referenceMs.Value });
        }

        return anchors;
    }

    private double GetArrival(Entry entry)
    {
        if (entry.Listeners.Count == 0)
            return Median(entry.Performers.Values);
        var heard = Median(entry.Listeners.Values);
        if (entry.Performers.Count < 2)
            return heard;

        // All the bards have to be measured alike, so what the performers say is moved to where the listener would be
        var expected = Median(entry.Performers.Values) + GetListenerDistance();
        return Math.Abs(heard - expected) > MaxApartMs ? expected : heard;
    }

    /// <summary>A listener with a slow connection gets every packet later. It does not matter, being the same for all the bards.</summary>
    private double GetListenerDistance()
    {
        var distances = _recent.Where(e => e.FirstListeners.Count > 0 && e.FirstPerformers.Count > 1)
            .Select(e => Median(e.FirstListeners.Values) - Median(e.FirstPerformers.Values))
            .ToList();
        return distances.Count == 0 ? 0 : Median(distances);
    }

    // A value that was measured: the average of two server batches would fit neither
    private static double Median(IReadOnlyCollection<double> values) => values.Order().ElementAt((values.Count - 1) / 2);
}
