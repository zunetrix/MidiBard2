using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Extensions.Time;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>The row above the roll: panel, view options, grid, song position on the left; fit and zoom on the right.</summary>
internal partial class PianoRollWindow
{
    /// <summary>Copies the saved options to the view.</summary>
    private void ApplySettings()
    {
        var settings = Settings;
        State.ShowLeftPanel = settings.ShowLeftPanel;
        State.ShowNoteLabel = settings.ShowNoteLabel;
        State.ShowNoteBorder = settings.ShowNoteBorder;
        State.ShowSeconds = settings.ShowSeconds;
        State.ShowC3C6Range = settings.ShowC3C6Range;
        State.ShowVoiceLimit = settings.ShowVoiceLimit;
        State.ShowProgramChangeMarkers = settings.ShowProgramChangeMarkers;
        State.ShowTempoMarkers = settings.ShowTempoMarkers;
        State.BeatDivision = settings.GridDivision;
        State.MaxVoiceLimit = settings.MaxVoices;
        State.GroupVoiceLimitRegions = settings.GroupVoiceLimitRegions;
    }

    private void SaveSettings()
    {
        ApplySettings();
        Config.PersistViewSettings();
    }

    private void DrawHeader()
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 4f * scale));

        PianoRollCanvas.ToggleIconButton(FontAwesomeIcon.List, "##leftPanel", State.ShowLeftPanel, "Tracks, voice limit and program changes.", () =>
        {
            Settings.ShowLeftPanel = !Settings.ShowLeftPanel;
            SaveSettings();
        });

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Eye, "##viewOptions", "What the piano roll shows."))
            ImGui.OpenPopup("##viewOptionsPopup");
        DrawViewOptions();

        ImGui.SameLine();
        PianoRollCanvas.ToggleIconButton(FontAwesomeIcon.ICursor, "##follow", State.AutoFollowPlayback, Language.main_btn_visualizer_follow_playback, () =>
        {
            State.AutoFollowPlayback = !State.AutoFollowPlayback;
            _followedTime = -1; // jump to the playback now
            Settings.FollowPlayback = State.AutoFollowPlayback;
            SaveSettings();
        });

        ImGui.SameLine();
        if (PianoRollCanvas.GridCombo(State, "Grid: the time lines drawn."))
        {
            Settings.GridDivision = State.BeatDivision;
            SaveSettings();
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{State.TimelinePos.FormatSecondsToTime()} / {_maxTime.FormatSecondsToTime()}");
        if (_session.Current.GetCurrentTime(TimeSpanType.Midi) is { } time && _tempoMap != null)
        {
            var signature = _tempoMap.GetTimeSignatureAtTime(time);
            ImGui.SameLine();
            ImGui.TextDisabled($"{_session.Current.GetBpm():0.#} BPM  {signature.Numerator}/{signature.Denominator}");
        }

        if (_shownNotes.OutOfRange > 0)
        {
            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Orange))
                ImGui.TextUnformatted($"{_shownNotes.OutOfRange} outside C3-C6");
            ImUi.ToolTip("Notes of the shown tracks that the game has no key for. Right-click a track to see them moved into the range.");
        }

        DrawHeaderZoom();
    }

    private void DrawHeaderZoom()
    {
        // the notes of the view of the last frame: they only have to say that there is more above or below
        var above = _shownNotes.CountAbove(_view.EndNote);
        var below = _shownNotes.CountBelow(_view.StartNote);
        if (_view.NoteHeight <= 0) above = below = 0;

        var width = ImUi.GetIconButtonsWidth(FontAwesomeIcon.ArrowsAltV, FontAwesomeIcon.Compress, FontAwesomeIcon.SearchMinus,
            FontAwesomeIcon.SearchPlus, FontAwesomeIcon.Undo);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        if (above > 0) width += ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowUp) + gap;
        if (below > 0) width += ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowDown) + gap;
        ImGui.SameLine();
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - width));

        if (above > 0)
        {
            if (ImUi.IconButton(FontAwesomeIcon.ArrowUp, "##notesAbove", $"{above} note(s) above the view. Click to scroll to them.", Style.Colors.Orange))
                ScrollToNote(_shownNotes.NextAbove(_view.EndNote));
            ImGui.SameLine();
        }
        if (below > 0)
        {
            if (ImUi.IconButton(FontAwesomeIcon.ArrowDown, "##notesBelow", $"{below} note(s) below the view. Click to scroll to them.", Style.Colors.Orange))
                ScrollToNote(_shownNotes.NextBelow(_view.StartNote));
            ImGui.SameLine();
        }

        PianoRollCanvas.ToggleIconButton(FontAwesomeIcon.ArrowsAltV, "##fitPlayable", _pitchFit.Mode == PianoRollPitchMode.FitPlayableRange,
            "Fit C3-C6, the range the game plays.", () => _pitchFit.Request(PianoRollPitchMode.FitPlayableRange));
        ImGui.SameLine();
        PianoRollCanvas.ToggleIconButton(FontAwesomeIcon.Compress, "##fitNotes", _pitchFit.Mode == PianoRollPitchMode.FitTrackNotes,
            "Fit the notes of the shown tracks.", () => _pitchFit.Request(PianoRollPitchMode.FitTrackNotes));
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.SearchMinus, "##zoomOut", "Zoom out (Ctrl + wheel)."))
            ZoomTime(1f / 1.25f);
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.SearchPlus, "##zoomIn", "Zoom in (Ctrl + wheel)."))
            ZoomTime(1.25f);
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Undo, "##zoomReset", """
            Reset zoom: default time zoom and the C3-C6 range.

            Wheel: scroll the notes
            Shift + wheel: scroll the time
            Ctrl + wheel: zoom the time
            Alt + wheel: zoom the notes
            Drag: move the view
            """))
        {
            ZoomTime(PianoRollCanvas.DefaultPixelsPerSecond / State.TimePixelsPerSecond);
            _pitchFit.Request(PianoRollPitchMode.FitPlayableRange);
        }
    }

    private void ScrollToNote(int? note)
    {
        if (note is not { } target) return;
        var visible = _view.VisibleNotes;
        State.CameraTopNote = Math.Clamp(target + visible * 0.5f, MathF.Min(visible, 127f), 128f);
        _pitchFit.Release();
    }

    private void DrawViewOptions()
    {
        var width = 280f * ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, float.MaxValue));
        using var popup = ImUi.Popup("##viewOptionsPopup");
        if (!popup) return;

        var settings = Settings;
        ViewOption("Note names", settings.ShowNoteLabel, v => settings.ShowNoteLabel = v, "Shown when the notes are tall and wide enough.");
        ViewOption("Note borders", settings.ShowNoteBorder, v => settings.ShowNoteBorder = v);
        ViewOption("Time in seconds", settings.ShowSeconds, v => settings.ShowSeconds = v);
        ViewOption("C3-C6 range", settings.ShowC3C6Range, v => settings.ShowC3C6Range = v,
            "Darkens the notes the game has no key for and outlines the ones the tracks have there in red.");
        ViewOption("Voice limit", settings.ShowVoiceLimit, v => settings.ShowVoiceLimit = v, "Marks in red where too many notes sound at once.");
        ViewOption("Program changes", settings.ShowProgramChangeMarkers, v => settings.ShowProgramChangeMarkers = v);
        ViewOption("Tempo changes", settings.ShowTempoMarkers, v => settings.ShowTempoMarkers = v);
        ViewOption("Track name transpose", settings.UseTrackNameTranspose, v =>
        {
            settings.UseTrackNameTranspose = v;
            foreach (var track in State.Tracks) track.UseTrackNameTranspose = v;
        }, "Shows the notes with the octave in the track name (Lute+1). A right click on a track changes only that one.");
        ViewOption("Move into C3-C6", settings.UseAutoAdapt, v =>
        {
            settings.UseAutoAdapt = v;
            foreach (var track in State.Tracks) track.UseAutoAdapt = v;
        }, "Shows the notes outside C3-C6 an octave or more up or down, inside the range. A right click on a track changes only that one.");
    }

    private void ViewOption(string label, bool value, Action<bool> apply, string? help = null)
    {
        if (!ImUi.SettingToggle(label, ref value, help)) return;
        apply(value);
        SaveSettings();
    }
}
