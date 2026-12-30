using System;

namespace MidiBard;

/// <summary>How many notes a set of tracks has on each key, as shown (transposed).</summary>
internal sealed class PianoRollNoteCounts
{
    private const int Keys = 128;
    private readonly int[] _counts = new int[Keys];

    public int OutOfRange { get; private set; }

    /// <summary>Lowest and highest key with notes; null without notes.</summary>
    public (int Low, int High)? Range { get; private set; }

    public void Clear()
    {
        Array.Clear(_counts);
        OutOfRange = 0;
        Range = null;
    }

    public void Add(TrackDisplayState track)
    {
        foreach (var (_, _, noteNumber) in track.Notes)
        {
            var note = Math.Clamp(track.GetDisplayNote(noteNumber), 0, Keys - 1);
            _counts[note]++;
            if (!PianoRollCanvas.IsPlayable(note)) OutOfRange++;
            Range = Range is { } range ? (Math.Min(range.Low, note), Math.Max(range.High, note)) : (note, note);
        }
    }

    public int CountAbove(int note)
    {
        var count = 0;
        for (var n = Math.Max(0, note + 1); n < Keys; n++) count += _counts[n];
        return count;
    }

    public int CountBelow(int note)
    {
        var count = 0;
        for (var n = Math.Min(Keys, note) - 1; n >= 0; n--) count += _counts[n];
        return count;
    }

    /// <summary>The closest key with notes above <paramref name="note"/>.</summary>
    public int? NextAbove(int note)
    {
        for (var n = Math.Max(0, note + 1); n < Keys; n++)
            if (_counts[n] > 0) return n;
        return null;
    }

    /// <summary>The closest key with notes below <paramref name="note"/>.</summary>
    public int? NextBelow(int note)
    {
        for (var n = Math.Min(Keys, note) - 1; n >= 0; n--)
            if (_counts[n] > 0) return n;
        return null;
    }
}
