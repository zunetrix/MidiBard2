namespace MidiBard;

internal static partial class MidiEditorOperationHelp
{
    public const string TrackCheckAll =
        "Check or clear all tracks. Track, Notes and Bard operations act on the checked tracks, or on the focused track when none is checked.";

    public const string TrackChecked =
        "Check to include this track in Track, Notes and Bard operations. Shift+click checks a range.";

    public const string TrackClearSelection =
        "Clear the checked tracks.";

    public const string TrackDeleteSelected =
        "Delete the checked tracks.";

    public const string TrackAddBlank =
        "Add a blank track after the focused track.";

    public const string TrackRow =
        """
        Click to edit this track in the piano roll.
        Double-click to rename. Drag to reorder.
        Right-click for track actions.
        """;

    public const string TrackChangeChannel =
        "Change track channel.";

    public const string TrackMute =
        "Mute: the editor preview does not play this track.";

    public const string TrackSolo =
        "Solo: while any track is soloed, the preview plays only the soloed tracks.";

    public const string TrackGhost =
        "Ghost notes: show this track dimmed behind the focused track in the piano roll.";

    public const string InspectorProgram =
        "MIDI program (General MIDI instrument) of the track: replaces all its program changes. The track name is kept.";

    public const string TrackMuteAll =
        "Mute all tracks in the preview.";

    public const string TrackUnmuteAll =
        "Unmute all tracks and clear solo.";

    public const string TrackMuteBelow =
        "Mute this track and every track below it in the preview.";

    public const string TrackUnmuteBelow =
        "Unmute this track and every track below it in the preview.";

    public const string LaneZoomIn =
        "Zoom the lanes in (Ctrl + wheel over a lane). Zoomed in, the lanes follow the piano roll.";

    public const string LaneZoomOut =
        "Zoom the lanes out (Ctrl + wheel over a lane).";

    public const string LaneHeight =
        "Lane height: how tall each track's lane is (Auto: the row's own height).";

    public const string LaneFitSong =
        "Fit the whole song in the lanes.";

    public const string TrackGhostShowAll =
        "Show the ghost notes of all tracks behind the focused track.";

    public const string TrackGhostHideAll =
        "Hide the ghost notes of all tracks.";

    public const string MenuTarget =
        "Track, Notes and Bard operations act on the checked tracks. With no track checked, they act on the focused track (the one open in the piano roll).";

    public const string MenuMergeNeedsChecked =
        "Check two or more tracks to merge them into one.";

    public const string TrackLane =
        "Click or drag to focus this track and move the piano roll to that time.";

    public const string InspectorName =
        "Track name. Enter or clicking away saves, Esc cancels. Any name is accepted.";

    public const string InspectorOctave =
        "Octave suffix of the name (+1, -1...). MidiBard plays the track that many octaves up or down. It does not move the notes.";

    public const string InspectorTranspose =
        "Moves all the notes of the track by semitones (12 = one octave). The track name does not change.";

    public const string InspectorInstrument =
        "Pick an instrument: the track is renamed to it, keeping the octave suffix.";

    public const string TrackNameTransposeView =
        "Draw the notes with the name's octave suffix applied, as MidiBard plays them.";

    public const string AutoAdaptView =
        "Draw the notes folded into C3-C6, as MidiBard's auto adapt plays them.";

    public const string TrackPickInstrumentName =
        "Click to rename this track to a playable instrument.";

    public const string TrackUnknownInstrument =
        "Unknown instrument.";

    public const string TrackDelete =
        "Delete this track.";

    public const string Transpose =
        "Move selected track notes by semitone amount. Use the note range fields to affect only low, playable, or high note bands.";

    public const string TransposeCreateNew =
        "When enabled, writes transposed copies after the selected tracks and keeps the originals unchanged.";

    public const string Merge =
        "Merge selected tracks into a clone of the target track. Event options control whether non-note MIDI data is copied along with notes.";

    public const string MergeEvents =
        "Includes this MIDI event type from the selected source tracks in the merged output.";

    public const string MergeDeleteOriginal =
        "Deletes the selected source tracks after the merged track is created.";

    public const string MergeRemoveDuplicateEqualNotes =
        "Removes duplicate notes with the same MIDI note number and start tick.";

    public const string MergeNoteTolerance =
        "When > 0 overlapping or adjacent same-pitch notes are merged\ninto a single longer note using DryWetMidi's native merger.";

    public const string Quantize =
        "Move selected notes toward a rhythmic grid. Strength controls how far notes move toward the target grid position.";

    public const string QuantizeStrength =
        "1.0 = fully snapped to grid, 0.5 = halfway, 0.0 = no change.";

    public const string QuantizePreserveNoteLength =
        "When quantizing Start, moves the NoteOff by the same delta so duration is preserved.";

    public const string ChangeNoteLength =
        "Change the duration of notes whose current length falls inside the selected tick range. Useful for zero-length notes or very long notes from old editors or tab conversion.";

    public const string ChangeNoteLengthRange =
        "Only notes with a duration between the minimum and maximum tick values are changed.";

    public const string ChangeNoteLengthDeleteOriginal =
        "When enabled, replaces the selected tracks. When disabled, creates changed copies and keeps the originals.";

    public const string SetTrackProgram =
        "Set or add MIDI Program Change events on selected tracks. This can also rename tracks to match the selected FFXIV instrument or MIDI program.";

    public const string SetTrackProgramRename =
        "Renames selected tracks after changing the program so playback and assignment tools can infer the intended instrument.";

    public const string SetTrackProgramReplaceAll =
        "When off, only the earliest Program Change event is updated. Tracks without one get a new event at tick 0.";

    public const string MergeSongSimultaneous =
        "All tracks from both files start at time 0.\nUse when the two files play together (ensemble parts).";

    public const string MergeSongSequential =
        "The imported file is placed after the current file ends.\nUse for medleys or song sections.";

    public const string MergeSongIgnoreTempo =
        "When enabled, uses this file's tempo map and ignores the imported file's tempo.\nRequired when the two files have different BPM/time signatures.";
}
