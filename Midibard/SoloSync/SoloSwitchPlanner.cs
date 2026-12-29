using System;
using System.Collections.Generic;

using MidiBard.Control;

namespace MidiBard.SoloSync;

/// <summary>The instrument changes to <paramref name="Instrument"/> at <paramref name="AtMs"/> of the song.</summary>
internal readonly record struct SoloSwitch(double AtMs, uint Instrument);

/// <summary>
/// Chooses which notes a performer plays when its tracks need several instruments: a note needs its own instrument, and
/// each change takes time. Keeps as many notes as possible, so nothing is lost when the gaps are long enough, and the
/// smaller part is lost when two tracks sound together.
/// </summary>
internal static class SoloSwitchPlanner
{
    /// <summary>A long note may be cut to this length when the change needs the time.</summary>
    public const double MinRingMs = 250;

    /// <summary>
    /// When there is room, the change waits this long after the last note: the others hear it almost 2 s later, and it is
    /// not known whether putting the instrument away cuts what they did not hear yet.
    /// </summary>
    public const double TailMs = 2000;

    /// <param name="notes">In time order.</param>
    /// <param name="switchMs">Time a change takes.</param>
    /// <returns>Which notes to play, and the changes between them.</returns>
    public static (List<int> Played, List<SoloSwitch> Switches) Plan(
        IReadOnlyList<(double TimeMs, double LengthMs, uint Instrument)> notes, double switchMs)
    {
        // best[i]: the most notes that can be played when note i is the last one, coming from previous[i]
        var best = new int[notes.Count];
        var previous = new int[notes.Count];
        var lastOfKind = new Dictionary<uint, int>();
        // The best end of each instrument, among the notes a change now can still follow
        var bestEnd = new Dictionary<uint, int>();
        var reachable = 0;
        var end = -1;

        for (var i = 0; i < notes.Count; i++)
        {
            for (; notes[reachable].TimeMs + MinRingMs + switchMs <= notes[i].TimeMs; reachable++)
            {
                var kindBefore = GetKind(notes[reachable].Instrument);
                if (!bestEnd.TryGetValue(kindBefore, out var j) || best[reachable] >= best[j])
                    bestEnd[kindBefore] = reachable;
            }

            var kind = GetKind(notes[i].Instrument);
            previous[i] = lastOfKind.GetValueOrDefault(kind, -1);
            foreach (var (other, j) in bestEnd)
            {
                if (other != kind && (previous[i] < 0 || best[j] > best[previous[i]]))
                    previous[i] = j;
            }

            best[i] = 1 + (previous[i] < 0 ? 0 : best[previous[i]]);
            lastOfKind[kind] = i;
            if (end < 0 || best[i] > best[end])
                end = i;
        }

        List<int> played = [];
        for (var i = end; i >= 0; i = previous[i])
            played.Add(i);
        played.Reverse();

        List<SoloSwitch> switches = [];
        for (var i = 1; i < played.Count; i++)
        {
            var (before, after) = (notes[played[i - 1]], notes[played[i]]);
            if (!CanShareInstrument(before.Instrument, after.Instrument))
                switches.Add(new SoloSwitch(Math.Min(after.TimeMs - switchMs, before.TimeMs + before.LengthMs + TailMs), after.Instrument));
        }

        return (played, switches);
    }

    /// <summary>Between guitars only the tone changes, which needs no time.</summary>
    public static bool CanShareInstrument(uint a, uint b) => GetKind(a) == GetKind(b);

    private static uint GetKind(uint instrument) => GuitarInstruments.IsGuitar(instrument) ? GuitarInstruments.Overdriven : instrument;
}
