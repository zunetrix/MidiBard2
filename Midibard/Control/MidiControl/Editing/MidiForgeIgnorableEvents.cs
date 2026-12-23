#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Core;

namespace MidiBard.Control.MidiControl.Editing;

/// <summary>A kind of MIDI event that can be left out when a song is imported.</summary>
/// <param name="Id">Saved in the configuration: do not change.</param>
/// <param name="IgnoredByDefault">The game does not use it, or it is only a note of who made the file.</param>
public sealed record MidiForgeIgnorableEvent(
    string Id,
    string Label,
    bool IgnoredByDefault,
    Predicate<MidiEvent> Matches);

public static class MidiForgeIgnorableEvents
{
    public const string FileDetails = "fileDetails";
    public const string Lyrics = "lyrics";
    public const string Markers = "markers";
    public const string ProgramData = "programData";
    public const string Texts = "texts";

    public static readonly IReadOnlyList<MidiForgeIgnorableEvent> All =
    [
        Control("sustain", "Sustain pedal (CC 64)", true, 64),
        Control("breath", "Breath (CC 2)", true, 2),
        Control("modulation", "Modulation (CC 1)", true, 1),
        Control("pan", "Pan (CC 10)", true, 10),
        Control("effects", "Reverb, chorus and effects (CC 91-95)", true, 91, 92, 93, 94, 95),
        Control("filters", "Filter and envelope (CC 71-75)", true, 71, 72, 73, 74, 75),
        Control("notesOff", "All notes off (CC 120, 123)", true, 120, 123),
        // a song can use it to end a pitch bend: without it the next notes would stay bent
        Control("resetControllers", "Reset controllers (CC 121)", false, 121),
        Control("volume", "Volume (CC 7)", false, 7),
        Control("expression", "Expression (CC 11)", false, 11),
        new("pitchBend", "Pitch bend", false, midiEvent => midiEvent is PitchBendEvent),
        // kept by default: needed to export the LRC lyrics
        new(Lyrics, "Lyrics", false, midiEvent => midiEvent is LyricEvent),
        new(Texts, "Texts (comments or karaoke lyrics)", false, midiEvent => midiEvent is TextEvent),
        new(Markers, "Markers and cue points", true, midiEvent => midiEvent is MarkerEvent or CuePointEvent),
        new(FileDetails, "Copyright, device name and sequence number", true,
            midiEvent => midiEvent is CopyrightNoticeEvent or DeviceNameEvent or SequenceNumberEvent),
        new(ProgramData, "Data of other programs (mute, track colors)", true,
            midiEvent => midiEvent is SequencerSpecificEvent),
    ];

    public static IReadOnlyList<string> DefaultIds { get; } =
        All.Where(item => item.IgnoredByDefault).Select(item => item.Id).ToArray();

    /// <summary>The saved choice, or the default when nothing was chosen yet. An empty choice ignores nothing.</summary>
    public static HashSet<string> Resolve(IEnumerable<string>? savedIds)
        => (savedIds ?? DefaultIds).ToHashSet();

    public static Predicate<MidiEvent> CreateMatcher(IEnumerable<string> ids)
    {
        var chosen = ids.ToHashSet();
        var ignored = All.Where(item => chosen.Contains(item.Id)).ToArray();
        return midiEvent => ignored.Any(item => item.Matches(midiEvent));
    }

    private static MidiForgeIgnorableEvent Control(string id, string label, bool ignoredByDefault, params int[] controls)
        => new(id, label, ignoredByDefault,
            midiEvent => midiEvent is ControlChangeEvent control && controls.Contains((byte)control.ControlNumber));
}
