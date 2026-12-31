using System;

namespace MidiBard.BardSync;

/// <summary>
/// When a performer presses the key of each note, so that everyone hears the bards together. Measured in game:
/// <code>sound = arrival of the session's first packet + 1000 ms + slot * 50 ms</code>
/// The slot is counted on the performer's own grid, from the start of its send session. The first packet's delay
/// changes at every session and is the same for all its notes. Every note has a slot on the song's own grid, so the
/// correction only needs a whole number of slots between the two grids, and each key aims at the middle of its slot
/// (frame lateness then can't push it to the next one).
/// </summary>
internal static class SyncTiming
{
    /// <summary>
    /// From the start of a session to the arrival of its first packet, for a bard that needs no correction. Real values
    /// come in two groups, about 745 and 925 ms (288 sessions, 2026-12-29): with the slower one as reference most
    /// corrections make the bard wait, and few make it hurry, which costs notes.
    /// </summary>
    public const double ReferenceMs = 925;

    /// <summary>The middle of both groups: assumed until the session is measured.</summary>
    public const double TypicalArrivalMs = 835;

    /// <summary>
    /// Later than this is not the way of a packet but something that held them back. The game drops part of what it gets
    /// at once, so the bard can't be moved to fit: it has to start a new session.
    /// </summary>
    public const double MaxArrivalMs = ReferenceMs + 1500;

    private const double HalfSlotMs = SyncGridTracker.SlotMs / 2.0;

    /// <summary>Slot of a time on the song's grid.</summary>
    public static int GetSlot(double songMs) => (int)Math.Floor(songMs / SyncGridTracker.SlotMs + 0.5);

    /// <summary>Slots between the song's grid and the grid of a measured session.</summary>
    public static int GetSlotShift(double timeZeroMs, double referenceMs, double arrivalMs)
        => (int)Math.Round((timeZeroMs + referenceMs - arrivalMs) / SyncGridTracker.SlotMs);

    public static double GetPressTime(in SyncNote note, double timeZeroMs, in SyncAlignment alignment)
    {
        if (!alignment.Enabled)
            return timeZeroMs + note.TimeMs;

        // Not measured yet: the game rounds down to the slot, half a slot makes up for it
        if (alignment.SessionStartMs is not { } start)
            return timeZeroMs + note.TimeMs + ReferenceMs - TypicalArrivalMs + HalfSlotMs;

        return start + (note.Slot + alignment.SlotShift) * SyncGridTracker.SlotMs + HalfSlotMs;
    }

    /// <summary>How long after its place in the song a note is pressed, about: tells where a performer is in its part.</summary>
    public static double GetShift(double timeZeroMs, in SyncAlignment alignment)
        => GetPressTime(new SyncNote(0, 0, 0, 0, 0), timeZeroMs, alignment) - timeZeroMs;
}

/// <summary>How this performer's notes are placed right now.</summary>
/// <param name="Enabled">False: only the common start instant.</param>
/// <param name="SessionStartMs">Start of slot 0 of the open session once it is measured, or null.</param>
/// <param name="SlotShift">See <see cref="SyncTiming.GetSlotShift"/>.</param>
internal readonly record struct SyncAlignment(bool Enabled, double? SessionStartMs = null, int SlotShift = 0);
