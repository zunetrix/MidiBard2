using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.SoloSync;

/// <summary>
/// Host side of the correction: gathers when each client got the first packet of every opened session and decides one
/// arrival per session. A client that plays nothing hears what the audience hears, so its measure comes first; without
/// one, the median of the performers is used. The server delivers at different instants to each client, so no value fits
/// all of them. A session is decided again when its sound moved, or when a better report came late.
/// </summary>
internal sealed class SoloAnchorBook
{
    /// <summary>Wait after the first report of a session for those of the other clients (up to 200 ms apart were seen).</summary>
    private const double GatherMs = 250;

    /// <summary>Arrivals this close came in the same server batch: they are the same instant, so they round alike.</summary>
    public const double SameBatchMs = 10;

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

        public double? Decided { get; set; }

        /// <summary>What <see cref="Decided"/> was made from, before it was put together with its server batch.</summary>
        public double ReportedMs { get; set; }

        /// <summary>The performer did not get the anchor.</summary>
        public bool SendAgain { get; set; }
    }

    // The latest session of each performer
    private readonly Dictionary<uint, Entry> _entries = [];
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
            timeZeroMs = _timeZeroMs + Math.Ceiling((timeZeroMs - _timeZeroMs) / SoloGridTracker.SlotMs) * SoloGridTracker.SlotMs;

        _timeZeroMs = timeZeroMs;
        return timeZeroMs;
    }

    public void Observe(SoloArrival arrival, double nowMs)
    {
        if (!_entries.TryGetValue(arrival.Entity, out var entry) || Math.Abs(entry.StartMs - arrival.StartMs) > SameSessionMs)
        {
            // A late report of a session already replaced
            if (entry != null && arrival.StartMs < entry.StartMs)
                return;
            _entries[arrival.Entity] = entry = new Entry(arrival.Entity, arrival.StartMs, nowMs);
        }

        (arrival.FromListener ? entry.Listeners : entry.Performers)[arrival.Reporter] = arrival.ArrivalMs;
    }

    /// <summary>A performer opened a session. When it was decided already, the performer asks for its anchor again.</summary>
    public void Expect(SoloOpening opening)
    {
        if (_entries.TryGetValue(opening.Entity, out var entry) && Math.Abs(entry.StartMs - opening.StartMs) <= SameSessionMs)
            entry.SendAgain = true;
    }

    /// <summary>The sessions that can be decided now, and those that changed or were asked for again.</summary>
    /// <param name="listeners">Clients in the session that play nothing.</param>
    /// <param name="performers">Clients that play.</param>
    public List<SoloAnchor> Decide(double nowMs, int listeners, int performers)
    {
        List<SoloAnchor> anchors = [];
        foreach (var entry in _entries.Values.OrderBy(e => e.StartMs))
        {
            // Nobody gets its own packets
            var complete = listeners > 0 ? entry.Listeners.Count >= listeners : entry.Performers.Count >= performers - 1;
            if (entry.Decided == null && !complete && nowMs - entry.FirstReportMs < GatherMs)
                continue;

            var arrival = Median((entry.Listeners.Count > 0 ? entry.Listeners : entry.Performers).Values);
            if (entry.Decided != null && !entry.SendAgain && Math.Abs(arrival - entry.ReportedMs) <= SameBatchMs)
                continue;

            entry.SendAgain = false;
            entry.ReportedMs = arrival;
            if (_entries.Values.FirstOrDefault(e => e != entry && e.Decided is { } d && Math.Abs(d - arrival) <= SameBatchMs) is { } mate)
                arrival = mate.Decided!.Value;
            entry.Decided = arrival;

            // The first batch falls exactly on the song's grid, so only the others have a rounding error
            _referenceMs ??= SoloTiming.ReferenceMs + Math.IEEERemainder(arrival - _timeZeroMs - SoloTiming.ReferenceMs, SoloGridTracker.SlotMs);
            anchors.Add(new SoloAnchor { Entity = entry.Entity, StartMs = entry.StartMs, ArrivalMs = arrival, ReferenceMs = _referenceMs.Value });
        }

        return anchors;
    }

    // A value that was measured: the average of two server batches would fit neither
    private static double Median(IReadOnlyCollection<double> values) => values.Order().ElementAt((values.Count - 1) / 2);
}
