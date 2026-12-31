using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.BardSync;

internal enum SyncLeadInKind
{
    Off,
    SingleNote,
    Riff,
}

/// <summary>
/// Notes every performer plays right before the first note of the song. Only a note opens a send session (no silent event does), and a
/// session is measured about 1.2 s after it opens: with the lead-in that time is over when the song starts. The gaps stay
/// under the 3 s that close a session.
/// </summary>
internal static class SyncLeadIn
{
    private const double LengthMs = 200;

    // Time before the song, performance key. After the first note comes the time to measure: the rest sounds together
    private static readonly (double BeforeMs, int Key)[] SingleNote = [(2000, 12)];
    private static readonly (double BeforeMs, int Key)[] Riff = [(2400, 12), (1200, 12), (800, 16), (400, 19)];

    private static (double BeforeMs, int Key)[] GetPattern(SyncLeadInKind kind) => kind switch
    {
        SyncLeadInKind.SingleNote => SingleNote,
        SyncLeadInKind.Riff => Riff,
        _ => [],
    };

    /// <summary>From the first note of the lead-in to where it ends.</summary>
    public static double GetDurationMs(SyncLeadInKind kind) => GetPattern(kind).Select(n => n.BeforeMs).FirstOrDefault();

    /// <summary>The lead-in and, after it, the notes of the song from <paramref name="positionMs"/> on.</summary>
    /// <param name="endMs">Where the lead-in ends: the first note anyone plays, so a silence at the start can't close the sessions.</param>
    /// <param name="getCompensation">Delay of a key of the instrument, in ms.</param>
    public static List<SyncNote> Prepend(
        SyncLeadInKind kind, IReadOnlyList<SyncNote> notes, double positionMs, double endMs, uint instrument, Func<uint, int, int> getCompensation)
    {
        var lead = instrument == 0 ? [] : GetPattern(kind).Select(n =>
        {
            var time = endMs - n.BeforeMs + getCompensation(instrument, n.Key);
            return new SyncNote(time, LengthMs, SyncTiming.GetSlot(time), n.Key, instrument);
        });
        return [.. lead, .. notes.Where(n => n.TimeMs >= positionMs)];
    }
}
