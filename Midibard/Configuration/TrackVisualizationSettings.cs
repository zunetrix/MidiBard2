namespace MidiBard;

/// <summary>What the track visualization window (<see cref="PianoRollWindow"/>) shows.</summary>
public class TrackVisualizationSettings
{
    public const int DefaultMaxVoices = 16;

    public bool ShowLeftPanel { get; set; } = true;
    public bool FollowPlayback { get; set; } = true;
    public bool ShowNoteLabel { get; set; } = true;
    public bool ShowNoteBorder { get; set; } = true;
    public bool ShowSeconds { get; set; } = true;
    public bool ShowC3C6Range { get; set; } = true;
    public bool ShowVoiceLimit { get; set; } = true;
    public bool ShowProgramChangeMarkers { get; set; } = true;
    public bool ShowTempoMarkers { get; set; }
    public bool UseTrackNameTranspose { get; set; }
    public bool UseAutoAdapt { get; set; }
    public BeatSubdivision GridDivision { get; set; } = BeatSubdivision.Sixteenth;
    public int MaxVoices { get; set; } = DefaultMaxVoices;
    public bool GroupVoiceLimitRegions { get; set; } = true;
}
