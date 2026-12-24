using System;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control.MidiControl.Editing;
using MidiBard.Control.MidiControl.Editing.Commands.Track;
using MidiBard.Util;

namespace MidiBard;

/// <summary>
/// The focused track's properties. The name is edited in parts: the instrument (picker), the octave suffix
/// (stepper) and the free text name; all go through the one rename command.
/// </summary>
internal partial class MidiEditorWindow
{
    private static readonly string[] PitchClassNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    private static readonly int[] InspectorTransposeSteps = [-12, -1, 1, 12];

    private bool _showInspector = true;
    private EditableTrack? _inspectorNameTrack;
    private string _inspectorName = string.Empty;

    private static string FormatNoteName(int note)
        => (uint)note < 128u ? $"{PitchClassNames[note % 12]}{note / 12 - 1}" : "?";

    private void DrawInspectorPanel()
    {
        if (_file == null) return;
        using var timing = _frameTimings.Measure(EditorFrameSection.Inspector);

        if ((uint)_selectedTrackIndex >= (uint)_file.Tracks.Count)
        {
            ImGui.TextDisabled("No track focused.");
            return;
        }

        var index = _selectedTrackIndex;
        var track = _file.Tracks[index];
        var displayState = _previewTracks != null && index < _previewTracks.Length ? _previewTracks[index] : null;

        ImGui.TextDisabled("INSPECTOR");
        ImGui.SameLine();
        ImGui.TextUnformatted($"{GetCachedTrackDisplayNumber(index)} {track.DisplayName}");
        ImGui.Separator();

        if (track.IsConductorTrack)
        {
            ImGui.TextWrapped("Conductor track: the tempo map and time signatures of the song.");
            if (ImGui.Button("Set Tempo..."))
                OpenSetTempoPopup(0);
            ImGui.SameLine();
            if (ImGui.Button("Set Time Signature..."))
                OpenSetTimeSignaturePopup(0);
            return;
        }

        using var table = ImRaii.Table("##inspectorTable", 2, ImGuiTableFlags.SizingStretchProp);
        if (!table) return;
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.TableSetupColumn("##label", ImGuiTableColumnFlags.WidthFixed, 80f * scale);
        ImGui.TableSetupColumn("##value", ImGuiTableColumnFlags.WidthStretch);

        // Instrument
        InspectorLabel("Instrument", MidiEditorOperationHelp.InspectorInstrument);
        if (DrawTrackNameInstrumentPicker(track, index))
        {
            ImGui.SameLine();
            TryResolveTrackInstrumentIcon(track, index, out _, out var instrumentName);
            ImGui.AlignTextToFramePadding();
            if (string.IsNullOrWhiteSpace(instrumentName))
                ImGui.TextDisabled(MidiEditorOperationHelp.TrackUnknownInstrument);
            else
                ImGui.TextUnformatted(instrumentName);
        }

        // Octave suffix
        InspectorLabel("Octave", MidiEditorOperationHelp.InspectorOctave);
        var octave = MidiEditorTrackNaming.GetOctave(track.Name);
        using (ImRaii.Disabled(octave <= MidiEditorTrackNaming.MinOctave))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Minus, "##octaveDown"))
                RenameTrack(index, MidiEditorTrackNaming.WithOctave(track.Name, octave - 1));
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(octave == 0 ? " 0" : octave.ToString("+0;-0"));
        ImGui.SameLine();
        using (ImRaii.Disabled(octave >= MidiEditorTrackNaming.MaxOctave))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Plus, "##octaveUp"))
                RenameTrack(index, MidiEditorTrackNaming.WithOctave(track.Name, octave + 1));
        }

        // Transpose (moves the notes)
        InspectorLabel("Transpose", MidiEditorOperationHelp.InspectorTranspose);
        foreach (var semitones in InspectorTransposeSteps)
        {
            if (semitones != InspectorTransposeSteps[0])
                ImGui.SameLine();
            if (ImGui.Button($"{semitones:+0;-0}##inspectorTranspose{semitones}"))
                TransposeTrack(index, semitones);
            ImUi.ToolTip(MidiEditorOperationHelp.InspectorTranspose);
        }

        // Name (plain text)
        InspectorLabel("Name", MidiEditorOperationHelp.InspectorName);
        // Follow the track's name unless the user is typing in the field.
        if (!ReferenceEquals(_inspectorNameTrack, track) || (!_inspectorNameEditing && _inspectorName != track.Name))
        {
            _inspectorNameTrack = track;
            _inspectorName = track.Name;
        }
        ImGui.SetNextItemWidth(-1);
        var enter = ImGui.InputText("##inspectorName", ref _inspectorName, 256, ImGuiInputTextFlags.EnterReturnsTrue);
        _inspectorNameEditing = ImGui.IsItemActive();
        // Esc is handled by ImGui: it restores the text and leaves the field without an edit.
        if (enter || ImGui.IsItemDeactivatedAfterEdit())
            RenameTrack(index, _inspectorName.Trim());

        if (TrackNameParser.GetInstrumentId(_inspectorName) is { } nameInstrumentId
            && InstrumentHelper.Instruments != null
            && nameInstrumentId < (uint)InstrumentHelper.Instruments.Length)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"→ plays as {InstrumentHelper.Instruments[(int)nameInstrumentId].TrackName}");
        }

        // Channel and MIDI program
        InspectorLabel("Channel", MidiEditorOperationHelp.TrackChangeChannel);
        DrawTrackChannelPicker(track, index, -1);

        InspectorLabel("MIDI program", MidiEditorOperationHelp.InspectorProgram);
        DrawTrackProgramPicker(track, index);

        // Color
        if (displayState != null)
        {
            InspectorLabel("Color", null);
            var autoColor = PianoRollWindow.GetTrackColor(index, _file.Tracks.Count);
            var color = displayState.Color ?? autoColor;
            if (ImGui.ColorEdit4("##trackColor", ref color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel))
            {
                displayState.Color = color;
                displayState.AutoColorU32 = ImGui.ColorConvertFloat4ToU32(color);
            }
            if (displayState.Color.HasValue)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Reset##trackColorReset"))
                {
                    displayState.Color = null;
                    displayState.AutoColorU32 = ImGui.ColorConvertFloat4ToU32(autoColor);
                }
            }
        }

        // Facts
        if (GetTrackAnalysis(track) is { } analysis)
        {
            InspectorLabel("Notes", null);
            ImGui.TextUnformatted(analysis.NoteCount.ToString());
            if (analysis is { LowestNote: { } lo, HighestNote: { } hi })
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{FormatNoteName(lo)} - {FormatNoteName(hi)}");
            }

            InspectorLabel("Range", null);
            if (analysis.HasOutOfRangeNotes)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Orange))
                    ImGui.TextUnformatted($"{analysis.OutOfRangeAboveCount} above C6, {analysis.OutOfRangeBelowCount} below C3");
                ImUi.ToolTip(MidiEditorOperationHelp.OutOfRangeNotes(analysis.OutOfRangeAboveCount, analysis.OutOfRangeBelowCount));
            }
            else if (analysis.HasNotes)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Green))
                    ImGui.TextUnformatted("All in C3-C6");
            }
            else
            {
                ImGui.TextDisabled("-");
            }

            InspectorLabel("Chords", null);
            ImGui.TextUnformatted($"up to {analysis.MaxSimultaneousNotes} at once");
        }

        // Display options
        if (displayState != null)
        {
            InspectorLabel("View", null);
            bool useNameTranspose = displayState.UseTrackNameTranspose;
            if (ImGui.Checkbox("Octave suffix##inspNameTranspose", ref useNameTranspose))
                displayState.UseTrackNameTranspose = useNameTranspose;
            ImUi.ToolTip(MidiEditorOperationHelp.TrackNameTransposeView);
            bool autoAdapt = displayState.UseAutoAdapt;
            if (ImGui.Checkbox("Fold to C3-C6##inspAutoAdapt", ref autoAdapt))
                displayState.UseAutoAdapt = autoAdapt;
            ImUi.ToolTip(MidiEditorOperationHelp.AutoAdaptView);
        }
    }

    private bool _inspectorNameEditing;
    private string _programFilter = string.Empty;

    /// <summary>GM program combo with a filter: sets the track's program (all its program changes), keeps the name.</summary>
    private void DrawTrackProgramPicker(EditableTrack track, int index)
    {
        var current = GetTrackAnalysis(track)?.FirstProgramNumber;
        var preview = current is { } p && (uint)p < (uint)GmProgramComboItems.Length ? GmProgramComboItems[p] : "(none)";

        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##trackProgram", preview, ImGuiComboFlags.HeightLarge);
        if (!combo)
        {
            _programFilter = string.Empty;
            return;
        }

        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##programFilter", "Filter...", ref _programFilter, 64);

        for (int i = 0; i < GmProgramComboItems.Length; i++)
        {
            var label = GmProgramComboItems[i];
            if (_programFilter.Length > 0 && !label.Contains(_programFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var selected = current == i;
            if (ImGui.Selectable(label, selected) && !selected)
                SetTrackProgram(index, i);
            if (selected && ImGui.IsWindowAppearing())
                ImGui.SetScrollHereY(0.5f);
        }
    }

    private void SetTrackProgram(int index, int program)
    {
        var result = _editorCommandExecutor.Execute(
            new SetTrackProgramsCommand(),
            CreateEditorCommandContext(),
            new SetTrackProgramsCommandOptions(
                [index],
                new MidiForgeSetTrackProgramOptions(program, ReplaceAllProgramChanges: true, RenameTracks: false)));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    private static void InspectorLabel(string label, string? tooltip)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(label);
        if (tooltip != null)
            ImUi.ToolTip(tooltip);
        ImGui.TableNextColumn();
    }
}
