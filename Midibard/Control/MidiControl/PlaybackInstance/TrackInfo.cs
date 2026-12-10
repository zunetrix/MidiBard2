using Melanchall.DryWetMidi.Interaction;

namespace MidiBard;

public record TrackInfo
{
    public string[] TrackNameEventsText { get; init; }
    public string[] ProgramChangeEventsText { get; init; }
    public int NoteCount { get; init; }
    public Note LowestNote { get; init; }
    public Note HighestNote { get; init; }
    public MetricTimeSpan DurationMetric { get; init; }
    public long DurationMidi { get; init; }
    public string TrackName { get; init; }
    public int Index { get; set; }
    public bool IsProgramElectricGuitar { get; set; }

    private int? _transposeFromTrackName;
    public int TransposeFromTrackName => _transposeFromTrackName ??= TrackNameParser.GetTranspose(TrackName);

    public override string ToString()
    {
        return $"{TrackName} / {NoteCount} notes / {LowestNote}-{HighestNote}";
    }

    /// <summary>
    /// Maps a MIDI note number to a game note (C3=0, C6=36).
    /// Optionally wraps out-of-range notes back into the 0-36 playable window
    /// using the same algorithm as BardPlayDevice.
    /// </summary>
    /// <param name="noteNumber">Raw MIDI note number.</param>
    /// <param name="transposeGlobal">Semitone offset applied after mapping to game range.</param>
    /// <param name="adaptOOR">Whether to wrap OOR notes into the playable range.</param>
    /// <returns>Game note in range 0-36 (may exceed if adaptOOR is false).</returns>
    public static int TranslateNoteNumber(int noteNumber, int transposeGlobal = 0, bool adaptOOR = false)
    {
        noteNumber = noteNumber - 48 + transposeGlobal;
        if (adaptOOR)
        {
            while (noteNumber < 0) noteNumber += 12;
            while (noteNumber > 36) noteNumber -= 12;
        }
        return noteNumber;
    }
}
