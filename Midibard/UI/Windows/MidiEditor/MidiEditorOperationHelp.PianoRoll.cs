namespace MidiBard;

internal static partial class MidiEditorOperationHelp
{
    public const string PianoRollKeyboardShortcuts = """
        Mouse:
        Left and right buttons use the tools picked in the top bar (L and R).
        Pointer: click a note to select it, drag to move, drag an edge to resize,
        drag on empty space to box select; Ctrl adds to the selection.
        Middle drag or Space + drag = Pan
        Alt + left-click = Draw a note (with the pointer)
        Alt + right-click = Erase a note
        Hold Shift while dragging = Keep timing fixed
        Hold Alt after drag starts = Keep pitch fixed

        Wheel = Scroll up/down, Shift + wheel = Scroll left/right
        Ctrl + wheel = Zoom time, Alt + wheel = Zoom pitch

        Keyboard:
        1-4 = Left tool (Pointer, Pencil, Eraser, Hand), T = Tool menu
        Home = Fit C3-C6
        Ctrl + A = Select all notes
        Ctrl + C / Ctrl + V = Copy or paste selected notes
        Ctrl + Up / Down = Transpose selected notes by an octave
        Ctrl + Left / Right = Move selected notes by the active grid
        Ctrl + Z / Ctrl + Y = Undo / Redo, Ctrl + S = Save, Ctrl + O = Open
        Delete = Delete selected notes, Esc = Clear selection
        """;

    public const string LeftTool =
        "Tool for the left mouse button (keys 1-4, T opens the tool menu).";

    public const string RightTool =
        "Tool for the right mouse button. Context menu opens the note menu.";

    public const string PencilLength =
        "On: a new note takes the length of the last note drawn or resized. Off: the grid length.";

    public const string FitPlayableRange =
        "Fit C3-C6, the range the game plays (Home).";

    public const string FitTrackNotes =
        "Fit the focused track's notes.";

    public const string ZoomIn = "Zoom in (Ctrl + wheel).";

    public const string ZoomReset =
        "Reset zoom: default time zoom and the C3-C6 range.";

    public const string ZoomOut = "Zoom out (Ctrl + wheel).";

    public static string OutOfRangeNotes(int above, int below) =>
        $"{above} note(s) above C6 and {below} below C3: the game cannot play them. Bard > Range / Transpose fixes them.";

    public static string NotesAboveView(int count) =>
        $"{count} note(s) of this track are above the view. Click to scroll to them.";

    public static string NotesBelowView(int count) =>
        $"{count} note(s) of this track are below the view. Click to scroll to them.";

    public const string PlayheadPosition = "Bar : beat at the playhead.";

    public const string TopBarTempo = "Tempo at the playhead. Click to set the tempo from here.";

    public const string TopBarTimeSignature = "Time signature at the playhead. Click to change it from here.";

    public const string GridDivision =
        "Grid: the time lines drawn, and the step that snapping, the pencil and Ctrl + Left/Right use.";

    public static string ClearNoteSelection(int count) =>
        $"Clear note selection ({count}).";

    public const string DeleteSelectedNotes =
        "Delete selected notes.";

    public const string SnapToGridOn =
        "Snap to grid: ON";

    public const string SnapToGridOff =
        "Snap to grid: OFF";

    public const string PencilAutoTrimOn =
        "Auto-trim: ON - new notes are shortened before the next same-pitch note.";

    public const string GlueNotes =
        "Merge selected notes of the same pitch into single notes spanning the full duration of each group.";

    public const string SplitSelectedNotesInHalf =
        "Split each selected note into two equal halves at its midpoint.";

    public const string RepeatLoop =
        """
        Repeat selected notes at a musical interval until a stop condition is met.
        Trim to fit skips looped notes that would overlap existing notes on the same track.
        """;

    public const string QuantizeSelectedNotes =
        "Move selected notes toward a rhythmic grid.";

    public const string NudgeLeft =
        "Move selected notes left by one grid step.";

    public const string NudgeRight =
        "Move selected notes right by one grid step.";

    public const string PianoRollAddNoteHere =
        "Add a new note at the clicked position using the current pencil note size.";
}
