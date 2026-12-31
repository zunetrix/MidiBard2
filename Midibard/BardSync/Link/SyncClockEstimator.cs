using System;
using System.Linq;

namespace MidiBard.BardSync.Link;

/// <summary>
/// How far another computer's <see cref="SyncClock"/> is from this one, from pings: the answer carries the other clock,
/// taken as halfway between sending and receiving. A tunnel delays some pings much more than others and rarely the same
/// both ways, so only those close to the fastest one count, and the median of their offsets is used.
/// </summary>
internal sealed class SyncClockEstimator
{
    private const int WindowSize = 32;

    /// <summary>Pings slower than the fastest one by more than this are ignored.</summary>
    private const double ToleranceMs = 20;

    private readonly (double RoundTripMs, double OffsetMs)[] _samples = new (double, double)[WindowSize];
    private int _next;

    public int Count { get; private set; }

    /// <summary>The other clock minus this one.</summary>
    public double OffsetMs { get; private set; }

    /// <summary>The fastest round trip lately; the offset can't be wrong by more than half of it.</summary>
    public double RoundTripMs { get; private set; }

    /// <param name="sentMs">This clock, when the ping left.</param>
    /// <param name="otherMs">The other clock, when it answered.</param>
    /// <param name="receivedMs">This clock, when the answer arrived.</param>
    public void Add(double sentMs, double otherMs, double receivedMs)
    {
        var roundTrip = receivedMs - sentMs;
        if (roundTrip < 0 || !double.IsFinite(otherMs))
            return;

        _samples[_next] = (roundTrip, otherMs - (sentMs + receivedMs) / 2);
        _next = (_next + 1) % WindowSize;
        Count = Math.Min(Count + 1, WindowSize);

        var samples = _samples.Take(Count).ToList();
        RoundTripMs = samples.Min(s => s.RoundTripMs);
        var offsets = samples.Where(s => s.RoundTripMs <= RoundTripMs + ToleranceMs).Select(s => s.OffsetMs).Order().ToList();
        OffsetMs = (offsets[(offsets.Count - 1) / 2] + offsets[offsets.Count / 2]) / 2;
    }

    public void Reset()
    {
        _next = 0;
        Count = 0;
        OffsetMs = 0;
        RoundTripMs = 0;
    }
}
