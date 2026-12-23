using System.Collections.Generic;

namespace MidiBard;

public class MidiEditorViewSettings
{
    public bool ShowTrackPanel { get; set; } = true;
    public bool ShowEventPanel { get; set; } = false;
    public bool ShowLeftPanel { get; set; } = false;
    public bool ShowNoteLabel { get; set; } = true;
    public bool ShowNoteBorder { get; set; } = true;
    public bool ShowSeconds { get; set; } = true;
    public bool ShowC3C6Range { get; set; } = true;
    public bool UseTrackNameTranspose { get; set; } = false;
    public bool UseAutoAdapt { get; set; } = false;
    public bool ShowProgramChangeMarkers { get; set; } = false;
    public bool ShowTempoMarkers { get; set; } = false;
    public bool ShowTimeSignatureMarkers { get; set; } = false;
    public bool ShowNotePreview { get; set; } = true;
    public bool InvertVerticalDrag { get; set; }
    public bool ShowInspector { get; set; } = true;
    public bool ExpandedTrackRows { get; set; } = false;
    /// <summary>Minimum track row height, in unscaled pixels, so the lane thumbnails have room; 0 = the row's own height.</summary>
    public float TrackLaneHeight { get; set; } = 0f;
    public float ArrangeHeight { get; set; } = 0f;
    public EditorMouseTool LeftTool { get; set; } = EditorMouseTool.Pointer;
    public EditorMouseTool RightTool { get; set; } = EditorMouseTool.ContextMenu;
    public bool PencilUseLastLength { get; set; } = true;
    /// <summary>Length of a new pencil note when <see cref="PencilUseLastLength"/> is off: 0 = the grid step, N = a 1/N note.</summary>
    public int PencilNoteValue { get; set; } = 0;
    public bool PencilDotted { get; set; }
    public bool PencilTriplet { get; set; }
    public bool PencilAutoTrim { get; set; } = true;
    /// <summary>Ids of the MIDI events left out on import; null = the default ones, so a new default reaches who never chose.</summary>
    public List<string> IgnoredImportEvents { get; set; }
}
