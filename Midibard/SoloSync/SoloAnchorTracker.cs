using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.SoloSync;

/// <summary>
/// Listener side of the anchor correction. The game plays a performer's notes from the arrival of the first packet of
/// their send session, plus one second; later packets don't move it. Two performers whose first packets arrive apart
/// stay that far apart until the session closes, so the early ones have to wait for the latest.
/// Compares arrivals on this client only: no common clock is needed.
/// </summary>
internal sealed class SoloAnchorTracker
{
    /// <summary>Packets come about every 500 ms while a session is open; a longer silence means a new session.</summary>
    public const double SessionGapMs = 1500;

    /// <summary>A bigger difference is not a late packet but someone who started later.</summary>
    public const int MaxDelayMs = 600;

    /// <summary>Arrivals this close came in the same server batch: they get the same delay.</summary>
    private const double SameBatchMs = 10;

    private readonly object _gate = new();
    private readonly Dictionary<uint, (double First, double Last)> _sessions = [];

    public void Observe(uint source, double timeMs)
    {
        lock (_gate)
        {
            _sessions[source] = _sessions.TryGetValue(source, out var session) && timeMs - session.Last <= SessionGapMs
                ? (session.First, timeMs)
                : (timeMs, timeMs);
        }
    }

    /// <summary>First arrival among the sessions opened since <paramref name="sinceMs"/>, or null.</summary>
    public double? FirstArrivalSince(double sinceMs)
    {
        lock (_gate)
        {
            var arrivals = _sessions.Values.Where(s => s.First >= sinceMs).Select(s => s.First).ToList();
            return arrivals.Count == 0 ? null : arrivals.Min();
        }
    }

    /// <summary>
    /// How long each performer whose session opened since <paramref name="sinceMs"/> has to wait to match the latest,
    /// in whole slots: the game places notes on 50 ms slots, a smaller step would only move some of them.
    /// </summary>
    public Dictionary<uint, int> GetDelays(double sinceMs)
    {
        lock (_gate)
        {
            var opened = _sessions.Where(s => s.Value.First >= sinceMs).ToList();
            if (opened.Count == 0)
                return [];

            var earliest = opened.Min(s => s.Value.First);
            opened.RemoveAll(s => s.Value.First - earliest > MaxDelayMs);
            var latest = opened.Max(s => s.Value.First);

            var delays = new Dictionary<uint, int>();
            var batch = double.MaxValue;
            foreach (var (source, session) in opened.OrderByDescending(s => s.Value.First))
            {
                if (batch - session.First > SameBatchMs)
                    batch = session.First;
                delays[source] = (int)Math.Round((latest - batch) / SoloGridTracker.SlotMs) * SoloGridTracker.SlotMs;
            }

            return delays;
        }
    }

    /// <summary>
    /// When a performer presses the key of a note. The game moves each note to a 50 ms slot of the performer's own
    /// grid, so every performer aims at the middle of the same slot, counted from the start of the part, moved by its
    /// delay. Frame lateness then can't push the note to the next slot.
    /// </summary>
    /// <param name="noteMs">When the note is due.</param>
    /// <param name="partStartMs">When the first note of the session was due (the same for every performer).</param>
    /// <param name="sessionStartMs">Start of slot 0 of this performer's session (<see cref="SoloGridTracker.GetSessionStartMs"/>).</param>
    /// <param name="delayMs">This performer's delay (<see cref="GetDelays"/>).</param>
    public static double GetPressTime(double noteMs, double partStartMs, double sessionStartMs, int delayMs)
    {
        var slot = Math.Floor((noteMs - partStartMs) / SoloGridTracker.SlotMs + 0.5);
        return sessionStartMs + slot * SoloGridTracker.SlotMs + delayMs + SoloGridTracker.SlotMs / 2.0;
    }

    public void Reset()
    {
        lock (_gate)
            _sessions.Clear();
    }
}
