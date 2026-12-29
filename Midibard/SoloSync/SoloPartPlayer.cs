using System;
using System.Collections.Generic;

namespace MidiBard.SoloSync;

/// <summary>What the player does in the game.</summary>
internal interface ISoloOutput
{
    /// <summary>False when the note can't be played now (another instrument, or none, is equipped).</summary>
    bool Press(in SoloNote note);

    void Release(int key);
}

/// <summary>
/// Plays the notes of this client when they are due. It has no position of its own: each note's time comes from the
/// common start instant and the current alignment, so nothing drifts and a late tick does not move the next notes.
/// </summary>
internal sealed class SoloPartPlayer(ISoloOutput output)
{
    /// <summary>A later note (the game froze, or the correction moved the bard ahead) is left out.</summary>
    public const double MaxLateMs = 100;

    /// <summary>The release goes in a packet slot too: in the same slot as the key it would erase the note.</summary>
    private const double MinHoldMs = SoloGridTracker.SlotMs;

    private sealed class Run(IReadOnlyList<SoloNote> notes, double timeZeroMs, double fromMs)
    {
        public IReadOnlyList<SoloNote> Notes { get; } = notes;
        public double TimeZeroMs { get; } = timeZeroMs;
        public double FromMs { get; } = fromMs;
        public int Next { get; set; }
    }

    private volatile Run? _run;

    // Only the ticking thread uses it
    private (int Key, double ReleaseAtMs)? _held;

    public bool IsPlaying => _run != null;

    public int Skipped { get; private set; }

    /// <summary>Plays from <paramref name="fromMs"/> on; earlier notes don't count as skipped.</summary>
    public void Start(IReadOnlyList<SoloNote> notes, double timeZeroMs, double fromMs)
    {
        Skipped = 0;
        _run = new Run(notes, timeZeroMs, fromMs);
    }

    /// <summary>Stops; the key held is released at the next tick.</summary>
    public void Stop() => _run = null;

    /// <summary>Plays what is due. Always called from the same thread, about every millisecond.</summary>
    public void Tick(double nowMs, in SoloAlignment alignment)
    {
        var run = _run;
        if (_held is { } held && (run == null || nowMs >= held.ReleaseAtMs))
        {
            _held = null;
            output.Release(held.Key);
        }

        while (run != null && run.Next < run.Notes.Count)
        {
            var note = run.Notes[run.Next];
            if (note.TimeMs < run.FromMs)
            {
                run.Next++;
                continue;
            }

            var late = nowMs - SoloTiming.GetPressTime(note, run.TimeZeroMs, alignment);
            if (late < 0)
                return;

            run.Next++;
            if (late > MaxLateMs)
                Skipped++;
            else if (output.Press(note))
                _held = (note.Key, nowMs + Math.Max(note.LengthMs, MinHoldMs));
        }
    }
}
