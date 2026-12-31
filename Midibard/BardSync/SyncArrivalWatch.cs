using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.BardSync;

/// <summary>
/// Follows when the sound of each performer's packets starts on this client, and reports it for every session they open.
/// The performer says when it opened, so an old packet still on its way, or a late one in the middle of a session, can't
/// be taken for the first.
/// <para>
/// The game plays the packets of a performer one after the other, 500 ms each. Only a packet that finds nothing left to
/// play starts <see cref="BufferMs"/> after it arrived. A session opened right after another one closed is therefore put
/// behind what is left of the old one and sounds too early, and one with little left to play can run dry and get late in
/// the middle (measured on a whole song, 2026-12-29: 5,883 of 5,896 notes follow this).
/// </para>
/// <para>
/// A client whose game froze gets all the packets of that time at once: their arrival tells nothing, and what the game
/// does with them does not follow the rule above. It reports nothing more about a performer until their packets stop long
/// enough for its game to have played everything (<see cref="Tick"/>).
/// </para>
/// </summary>
internal sealed class SyncArrivalWatch
{
    /// <summary>From the arrival of a packet to its sound, when nothing is left to play.</summary>
    public const double BufferMs = 1000;

    /// <summary>
    /// The game takes the next packet a little before the last one ends: with this left to play it already runs dry
    /// (one that came 13 ms before the end was too late, one that came 50 ms before was not).
    /// </summary>
    private const double TakeAheadMs = 30;

    /// <summary>A first packet slower than this is not waited for (668 ms was the slowest seen).</summary>
    private const double MaxTravelMs = 1500;

    // Packets can be seen a little "before" they left: the start is averaged from sends up to a frame late
    private const double ToleranceMs = 20;

    // Long enough to answer a performer that asks again
    private const double KeepMs = 10_000;
    private const double OpenMs = 1000;

    /// <summary>The game runs many frames a second, also in the background: this long without one, it froze.</summary>
    public const double FreezeMs = 300;

    /// <summary>The packets kept back by a freeze come in the first frames after it.</summary>
    private const double ThawMs = 200;

    /// <summary>Without a packet for this long, the game has nothing of the performer left to play.</summary>
    public const double DrainedMs = 2000;

    private sealed class Performer
    {
        public List<(long Number, double TimeMs, double SoundMs)> Packets { get; } = [];
        public long Count { get; set; }
        public double SoundEndMs { get; set; } = double.MinValue;

        public SyncOpening? Opening { get; set; }
        public long? FirstNumber { get; set; }
        public double? ReportedMs { get; set; }

        /// <summary>What the game has left to play is not known.</summary>
        public bool Unsure { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<uint, Performer> _performers = [];
    private double? _lastFrameMs;
    private double _thawEndMs = double.MinValue;

    /// <summary>Called every frame: a long time without it means that the game froze.</summary>
    public void Tick(double nowMs)
    {
        lock (_gate)
        {
            CheckFreeze(nowMs);
            _lastFrameMs = nowMs;
        }
    }

    // The packets may come before or after the tick of the first frame
    private void CheckFreeze(double nowMs)
    {
        if (_lastFrameMs is not { } last || nowMs - last <= FreezeMs)
            return;

        _lastFrameMs = nowMs;
        _thawEndMs = nowMs + ThawMs;
        foreach (var performer in _performers.Values)
        {
            performer.Unsure = true;
            performer.Opening = null;
        }
    }

    /// <summary>A packet arrived. Called on the game's thread.</summary>
    public void Observe(uint source, double timeMs)
    {
        lock (_gate)
        {
            CheckFreeze(timeMs);
            var performer = Get(source);
            if (timeMs < _thawEndMs)
            {
                performer.Unsure = true;
            }
            else if (performer.Unsure && (performer.Packets.Count == 0 || timeMs - performer.Packets[^1].TimeMs >= DrainedMs))
            {
                performer.Unsure = false;
                performer.SoundEndMs = double.MinValue;
            }

            var soundMs = timeMs > performer.SoundEndMs - TakeAheadMs ? timeMs + BufferMs : performer.SoundEndMs;
            performer.SoundEndMs = soundMs + SyncGridTracker.PacketPeriodMs;
            performer.Packets.RemoveAll(p => timeMs - p.TimeMs > KeepMs);
            performer.Packets.Add((performer.Count++, timeMs, soundMs));
        }
    }

    /// <summary>A performer opened a session. When it says so again, it got no answer and its session is reported again.</summary>
    public void Expect(SyncOpening opening)
    {
        lock (_gate)
        {
            var performer = Get(opening.Entity);
            if (performer.Opening is { } known && Math.Abs(known.StartMs - opening.StartMs) <= SyncAnchorBook.SameSessionMs)
            {
                performer.ReportedMs = null;
                return;
            }

            performer.Opening = opening;
            performer.FirstNumber = null;
            performer.ReportedMs = null;
        }
    }

    /// <summary>The sessions whose first packet arrived, and those whose sound moved since they were reported.</summary>
    public List<SyncArrival> Collect(double nowMs, bool isListener)
    {
        List<SyncArrival> arrivals = [];
        lock (_gate)
        {
            foreach (var performer in _performers.Values)
            {
                if (performer.Unsure || performer.Opening is not { } opening || performer.Packets.Count == 0)
                    continue;

                if (performer.FirstNumber == null)
                {
                    var sentMs = opening.StartMs + SyncGridTracker.PacketPeriodMs;
                    var index = performer.Packets.FindIndex(p => p.TimeMs >= sentMs - ToleranceMs && p.TimeMs <= sentMs + MaxTravelMs);
                    if (index < 0)
                        continue;
                    performer.FirstNumber = performer.Packets[index].Number;
                }

                var last = performer.Packets[^1];
                var arrivalMs = last.SoundMs - (last.Number - performer.FirstNumber.Value) * SyncGridTracker.PacketPeriodMs - BufferMs;
                if (performer.ReportedMs is { } reported && Math.Abs(reported - arrivalMs) <= SyncAnchorBook.SameBatchMs)
                    continue;

                performer.ReportedMs = arrivalMs;
                // The host makes them start again: until then there is nothing else to say
                if (arrivalMs - opening.StartMs > SyncTiming.MaxArrivalMs)
                    performer.Unsure = true;
                arrivals.Add(new SyncArrival { Entity = opening.Entity, StartMs = opening.StartMs, ArrivalMs = arrivalMs, FromListener = isListener });
            }
        }

        return arrivals;
    }

    /// <summary>Whether a performer sent a packet lately (one leaves every 500 ms while its session is open).</summary>
    public bool IsOpen(uint source, double nowMs)
    {
        lock (_gate)
            return _performers.TryGetValue(source, out var performer) && performer.Packets.Any(p => nowMs - p.TimeMs < OpenMs);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _performers.Clear();
            _lastFrameMs = null;
            _thawEndMs = double.MinValue;
        }
    }

    private Performer Get(uint source)
    {
        if (!_performers.TryGetValue(source, out var performer))
            _performers[source] = performer = new Performer();
        return performer;
    }
}
