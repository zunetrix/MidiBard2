using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Extensions.DryWetMidi;
using MidiBard.Extensions.Time;
using MidiBard.Resources;
using MidiBard.Util;

namespace MidiBard;

/// <summary>The panel on the left: the tracks, and the lists of voice limit points and program changes to jump to.</summary>
internal partial class PianoRollWindow
{
    private float _trackListContentHeight;
    private PianoRollProgramChange? _selectedProgramChange;

    private void DrawLeftPanel()
    {
        DrawTrackListHeader();

        var height = Math.Clamp(_trackListContentHeight, ImGui.GetFrameHeightWithSpacing(), MathF.Max(ImGui.GetFrameHeightWithSpacing(), ImGui.GetContentRegionAvail().Y * 0.5f));
        using (var list = ImRaii.Child("##TrackList", new Vector2(0, height)))
        {
            if (list)
            {
                foreach (var track in State.Tracks)
                    DrawTrackRow(track);
                _trackListContentHeight = ImGui.GetCursorPosY();
            }
        }

        ImGui.Spacing();
        using var tabs = ImRaii.TabBar("##PianoRollLists");
        if (!tabs) return;
        using (var tab = ImRaii.TabItem($"Voice limit ({State.VoiceLimitRegions.Count})###voiceLimitTab"))
        {
            if (tab) DrawVoiceLimitList();
        }
        using (var tab = ImRaii.TabItem($"Program changes ({_shownProgramChanges.Count})###programChangesTab"))
        {
            if (tab) DrawProgramChangeList();
        }
    }

    // ==================== Tracks ====================

    private void DrawTrackListHeader()
    {
        var anyVisible = Array.Exists(State.Tracks, t => t.Visible);
        if (DrawVisibleButton(anyVisible, anyVisible ? "Hide every track." : "Show every track."))
        {
            foreach (var track in State.Tracks) track.Visible = !anyVisible;
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"Tracks ({State.Tracks.Length})");
        ImGui.Separator();
    }

    private static bool DrawVisibleButton(bool visible, string tooltip)
    {
        var size = new Vector2(MathF.Max(ImUi.GetIconButtonWidth(FontAwesomeIcon.Eye), ImUi.GetIconButtonWidth(FontAwesomeIcon.EyeSlash)), ImGui.GetFrameHeight());
        return ImUi.IconButton(visible ? FontAwesomeIcon.Eye : FontAwesomeIcon.EyeSlash, "##visible", tooltip,
            visible ? null : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], size);
    }

    private void DrawTrackRow(TrackDisplayState track)
    {
        var info = track.TrackInfo;
        using var id = ImRaii.PushId(info.Index);

        if (DrawVisibleButton(track.Visible, track.Visible ? "Hide the track." : "Show the track."))
            track.Visible = !track.Visible;

        ImGui.SameLine();
        DrawTrackColor(track);

        ImGui.SameLine();
        var frame = ImGui.GetFrameHeight();
        var instrument = GetTrackInstrument(info.Index);
        if (instrument != 0 && instrument < InstrumentHelper.Instruments.Length)
            DalamudApi.TextureProvider.DrawIcon(InstrumentHelper.Instruments[instrument].IconId, new Vector2(frame));
        else
            ImGui.Dummy(new Vector2(frame));

        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], !track.Visible))
        using (ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0f, 0.5f)))
        {
            if (ImGui.Selectable($"{info.Index + 1:00} {info.TrackName}###name", _focusedTrack == info.Index, ImGuiSelectableFlags.None, new Vector2(0, frame)))
                FocusTrack(_focusedTrack == info.Index ? -1 : info.Index);
        }
        DrawTrackTooltip(info, instrument);

        using var menu = ImUi.ContextMenu("##trackOptions");
        if (!menu) return;
        if (ImGui.MenuItem("Show only this track"))
        {
            foreach (var other in State.Tracks) other.Visible = other == track;
        }
        ImGui.Separator();
        if (ImGui.MenuItem("Track name transpose", "", track.UseTrackNameTranspose))
            track.UseTrackNameTranspose = !track.UseTrackNameTranspose;
        if (ImGui.MenuItem("Move into C3-C6", "", track.UseAutoAdapt))
            track.UseAutoAdapt = !track.UseAutoAdapt;
    }

    /// <summary>The focused track is drawn over the others, which become ghost notes. -1 = no track.</summary>
    private void FocusTrack(int index)
    {
        _focusedTrack = index;
        if (index >= 0) State.Tracks[index].Visible = true;
        if (_pitchFit.Mode == PianoRollPitchMode.FitTrackNotes)
        {
            RefreshAnalysis();
            _pitchFit.Request(PianoRollPitchMode.FitTrackNotes);
        }
    }

    /// <summary>The instrument of the song's track configuration (it covers the whole party), else the one this client would play it with.</summary>
    private uint GetTrackInstrument(int track)
    {
        var tracks = _session.Current.MidiFileConfig?.Tracks;
        return tracks != null && track < tracks.Count && tracks[track] is { Instrument: > 0 } configured
            ? configured.Instrument
            : _session.Current.GetTrackInstrumentId(track);
    }

    private void DrawTrackTooltip(TrackInfo info, uint instrument)
    {
        if (!ImGui.IsItemHovered()) return;
        var facts = $"{info.TrackName}\n{InstrumentHelper.GetTrackName(instrument)}\n{info.NoteCount} notes, {info.LowestNote} - {info.HighestNote}";
        var changes = 0;
        foreach (var change in _programChanges)
            if (change.Track == info.Index) changes++;
        if (changes > 0) facts += $"\n{changes} program change(s)";
        ImUi.ToolTip($"{facts}\n\nClick: bring to the front, the other tracks dimmed\nRight-click: more options");
    }

    private void DrawTrackColor(TrackDisplayState track)
    {
        var frame = ImGui.GetFrameHeight();
        var size = MathF.Round(frame * 0.6f);
        var color = ImGui.ColorConvertU32ToFloat4(track.AutoColorU32);
        var y = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(y + (frame - size) * 0.5f);
        if (ImGui.ColorButton("##color", color, ImGuiColorEditFlags.NoTooltip, new Vector2(size)))
            ImGui.OpenPopup("##trackColor");
        if (ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.SameLine();
        ImGui.SetCursorPosY(y);
        ImGui.Dummy(new Vector2(0, frame));

        using var popup = ImUi.Popup("##trackColor");
        if (!popup) return;
        if (ImGui.ColorPicker4("##picker", ref color, ImGuiColorEditFlags.AlphaBar))
        {
            track.Color = color;
            RefreshTrackAutoColors(State.Tracks);
        }
        if (track.Color.HasValue && ImGui.Button(Language.common_action_reset))
        {
            track.Color = null;
            RefreshTrackAutoColors(State.Tracks);
        }
    }

    // ==================== Lists ====================

    private void DrawVoiceLimitList()
    {
        var settings = Settings;
        var max = settings.MaxVoices;
        if (ImUi.SettingInt("Max notes at once", ref max, 1, 30, TrackVisualizationSettings.DefaultMaxVoices, help: "A point is marked when this many notes of the shown tracks sound at once."))
        {
            settings.MaxVoices = max;
            SaveSettings();
        }
        var group = settings.GroupVoiceLimitRegions;
        if (ImUi.SettingToggle("Group close points", ref group, "Points less than a second apart count as one."))
        {
            settings.GroupVoiceLimitRegions = group;
            SaveSettings();
        }

        RefreshAnalysis();
        using var list = ImRaii.Child("##VoiceLimitList");
        if (!list) return;
        var regions = State.VoiceLimitRegions;
        if (regions.Count == 0)
        {
            ImGui.TextDisabled("Never reached.");
            return;
        }

        DrawJumpList(regions.Count, ImGui.GetTextLineHeightWithSpacing(), i =>
        {
            var region = regions[i];
            if (ImGui.Selectable($"{i + 1:000}  {region.start.GetDurationString()}  {region.noteCount} notes###region{i}", State.SelectedVoiceLimitItem == i))
            {
                State.SelectedVoiceLimitItem = i;
                JumpTo(region.start);
            }
        });
    }

    private void DrawProgramChangeList()
    {
        using var list = ImRaii.Child("##ProgramChangeList");
        if (!list) return;
        if (_shownProgramChanges.Count == 0)
        {
            ImGui.TextDisabled("None in the shown tracks.");
            return;
        }

        var rowHeight = ImGui.GetFrameHeight();
        DrawJumpList(_shownProgramChanges.Count, rowHeight + ImGui.GetStyle().ItemSpacing.Y, i =>
        {
            var change = _shownProgramChanges[i];
            var min = ImGui.GetCursorScreenPos();
            if (ImGui.Selectable($"###change{i}", _selectedProgramChange == change, ImGuiSelectableFlags.None, new Vector2(0, rowHeight)))
            {
                _selectedProgramChange = change;
                JumpTo(change.Seconds);
            }
            if (ImGui.IsItemHovered())
                DrawProgramChangeTooltip(change);

            var drawList = ImGui.GetWindowDrawList();
            var gap = 4f * ImGuiHelpers.GlobalScale;
            drawList.AddRectFilled(min, min + new Vector2(gap, rowHeight), State.Tracks[change.Track].AutoColorU32);
            var x = min.X + gap * 2f;
            if (change.Instrument != 0 && change.Instrument < InstrumentHelper.Instruments.Length)
                PianoRollCanvas.DrawGameIcon(drawList, InstrumentHelper.Instruments[change.Instrument].IconId, new Vector2(x, min.Y), rowHeight);
            x += rowHeight + gap;
            drawList.AddText(new Vector2(x, min.Y + (rowHeight - ImGui.GetTextLineHeight()) * 0.5f), ImGui.GetColorU32(ImGuiCol.Text),
                $"{change.Seconds.GetDurationString()}  {change.Track + 1:00}  {DryWetMidiExtensions.GetGMProgramName(change.Program)}");
        });
    }

    private void DrawProgramChangeTooltip(PianoRollProgramChange change)
    {
        var instrument = change.Instrument != 0 ? InstrumentHelper.GetTrackName(change.Instrument) : "no instrument in the game";
        ImUi.ToolTip($"{change.Seconds.GetDurationString()}  {State.Tracks[change.Track].TrackInfo.TrackName}\n" +
                     $"Program {change.Program + 1}: {DryWetMidiExtensions.GetGMProgramName(change.Program)}\n{instrument}");
    }

    private void JumpTo(double seconds)
    {
        StopFollowing();
        CenterViewOnTime(seconds);
    }

    private static void DrawJumpList(int count, float rowHeight, Action<int> drawRow)
    {
        var clipper = new ImGuiListClipper();
        clipper.Begin(count, rowHeight);
        while (clipper.Step())
        {
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                drawRow(i);
        }
        clipper.End();
    }
}
