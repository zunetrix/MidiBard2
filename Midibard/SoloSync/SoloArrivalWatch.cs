using System.Collections.Generic;
using System.Linq;

namespace MidiBard.SoloSync;

/// <summary>
/// Finds the first packet of each session another performer opened. The performer says when it opened, so an old packet
/// still on its way, or a late one in the middle of a session, can't be taken for the first.
/// </summary>
internal sealed class SoloArrivalWatch
{
    /// <summary>A first packet slower than this is not waited for (668 ms was the slowest seen).</summary>
    private const double MaxTravelMs = 1500;

    // Packets can be seen a little "before" they left: the start is averaged from sends up to a frame late
    private const double ToleranceMs = 20;

    private const double KeepMs = 4000;
    private const double OpenMs = 1000;

    private readonly object _gate = new();
    private readonly List<(uint Source, double TimeMs)> _packets = [];
    private readonly List<SoloOpening> _openings = [];

    /// <summary>A packet arrived. Called on the game's thread.</summary>
    public void Observe(uint source, double timeMs)
    {
        lock (_gate)
        {
            _packets.RemoveAll(p => timeMs - p.TimeMs > KeepMs);
            _packets.Add((source, timeMs));
        }
    }

    public void Expect(SoloOpening opening)
    {
        lock (_gate)
            _openings.Add(opening);
    }

    /// <summary>The openings whose first packet arrived; each one is returned once.</summary>
    public List<SoloArrival> Collect(double nowMs, bool isListener)
    {
        List<SoloArrival> arrivals = [];
        lock (_gate)
        {
            foreach (var opening in _openings.ToList())
            {
                var sentMs = opening.StartMs + SoloGridTracker.PacketPeriodMs;
                var packets = _packets
                    .Where(p => p.Source == opening.Entity && p.TimeMs >= sentMs - ToleranceMs && p.TimeMs <= sentMs + MaxTravelMs)
                    .Select(p => p.TimeMs)
                    .ToList();

                if (packets.Count > 0)
                    arrivals.Add(new SoloArrival { Entity = opening.Entity, StartMs = opening.StartMs, ArrivalMs = packets.Min(), FromListener = isListener });
                if (packets.Count > 0 || nowMs > sentMs + MaxTravelMs)
                    _openings.Remove(opening);
            }
        }

        return arrivals;
    }

    /// <summary>Whether a performer sent a packet lately (one leaves every 500 ms while its session is open).</summary>
    public bool IsOpen(uint source, double nowMs)
    {
        lock (_gate)
            return _packets.Any(p => p.Source == source && nowMs - p.TimeMs < OpenMs);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _packets.Clear();
            _openings.Clear();
        }
    }
}
