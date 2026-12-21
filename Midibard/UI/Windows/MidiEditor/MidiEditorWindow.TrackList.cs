using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl.Editing;
using MidiBard.Control.MidiControl.Editing.Commands.Track;
using MidiBard.Util;

namespace MidiBard;

/// <summary>
/// The track list: one row per track with its lane (a thumbnail of the whole song) in the same row. Click a row to
/// focus the track in the piano roll; the checkboxes choose the tracks the Track, Notes and Bard menus act on.
/// </summary>
internal partial class MidiEditorWindow
{
    private const float TrackIconScale = 1.0f;
    private int _lastCheckedTrackIndex = -1;
    private bool _focusTrackNameInput;
    private float _trackRowPitch; // measured distance between two track rows (0 until measured)

    private float GetTrackRowHeight()
    {
        var frame = ImGui.GetFrameHeight();
        var content = _compactTrackRows
            ? frame
            : frame + ImGui.GetTextLineHeight() + 2f * ImGuiHelpers.GlobalScale;
        // a taller row gives the lane thumbnail room to show pitch proportionally
        return MathF.Max(content, _trackLaneHeight * ImGuiHelpers.GlobalScale);
    }

    private void DrawTrackListPanel()
    {
        if (_file == null) return;

        var scale = ImGuiHelpers.GlobalScale;
        var frameH = ImGui.GetFrameHeight();
        var tableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable
                       | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.ScrollY;

        using var table = ImRaii.Table("##TrackTable", 3, tableFlags, ImGui.GetContentRegionAvail());
        if (!table) return;

        // Ctrl + wheel over a lane zooms the lanes: keep the list where it was
        var io = ImGui.GetIO();
        if (_laneCtrlWheelHovered && io.KeyCtrl && io.MouseWheel != 0f)
            ImGui.SetScrollY(_trackListScrollY);
        else
            _trackListScrollY = ImGui.GetScrollY();
        _laneCtrlWheelHovered = false;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("##chk", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, frameH);
        ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.WidthFixed, 300f * scale);
        ImGui.TableSetupColumn("Lane", ImGuiTableColumnFlags.WidthStretch);

        DrawTrackListHeaderRow();

        var tracks = _file.Tracks;
        if (_trackDisplayNumbers == null || _trackDisplayNumbers.Length != tracks.Count)
            RebuildTrackDisplayNumbers();

        // The clipper places the rows it skips (and the end of the list) with this height: a row drawn taller than it
        // (an instrument button with frame padding, an icon on the second line) would leave the last track outside
        // the scroll range. So the pitch measured between drawn rows is used once known.
        var rowHeight = GetTrackRowHeight();
        var estimate = rowHeight + ImGui.GetStyle().CellPadding.Y * 2f;
        var clipper = new ImGuiListClipper();
        clipper.Begin(tracks.Count, MathF.Max(estimate, _trackRowPitch));
        var measured = 0f;
        while (clipper.Step())
        {
            var previousTop = float.NaN;
            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var top = DrawTrackEntry(tracks[i], i, rowHeight);
                if (!float.IsNaN(previousTop))
                    measured = MathF.Max(measured, top - previousTop);
                previousTop = top;
            }
        }
        clipper.End();
        if (measured > 0f)
            _trackRowPitch = measured;
    }

    private void DrawTrackListHeaderRow()
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));

        ImGui.TableNextColumn();
        var playable = _file!.Tracks.Count(t => !t.IsConductorTrack);
        _globalTracksChecked = playable > 0 && _checkedTrackIndices.Count >= playable;
        if (ImGui.Checkbox("##GlobTrackChk", ref _globalTracksChecked))
        {
            if (_globalTracksChecked) SelectAllTracks();
            else ClearTrackSelection();
        }
        ImUi.ToolTip(MidiEditorOperationHelp.TrackCheckAll);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Tracks");
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Plus, "##addBlankTrack", MidiEditorOperationHelp.TrackAddBlank))
            AddBlankTrackAfterSelection();

        ImGui.SameLine();
        var allMuted = AllTracksMuted();
        if (ImUi.IconButton(allMuted ? FontAwesomeIcon.VolumeUp : FontAwesomeIcon.VolumeMute, "##muteAllTracks",
                allMuted ? MidiEditorOperationHelp.TrackUnmuteAll : MidiEditorOperationHelp.TrackMuteAll))
            SetAllTracksMuted(!allMuted);

        ImGui.SameLine();
        var anyGhosts = AnyGhostNotesShown();
        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonBlueNormal, anyGhosts))
        {
            if (ImUi.IconButton(anyGhosts ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, "##ghostAllTracks",
                    anyGhosts ? MidiEditorOperationHelp.TrackGhostHideAll : MidiEditorOperationHelp.TrackGhostShowAll))
                SetAllGhostNotes(!anyGhosts);
        }

        using (ImRaii.Disabled(_checkedTrackIndices.Count == 0))
        {
            ImGui.SameLine();
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Eraser, ImUiTone.Primary, "##clearTrackSel", MidiEditorOperationHelp.TrackClearSelection))
                ClearTrackSelection();

            ImGui.SameLine();
            if (ImUi.GuardIconButton(FontAwesomeIcon.Trash, "##batchDelTracks", tooltip: MidiEditorOperationHelp.TrackDeleteSelected, tone: ImUiTone.Danger))
                DeleteSelectedTracks();
        }

        if (_checkedTrackIndices.Count > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"{_checkedTrackIndices.Count} checked");
        }

        ImGui.TableNextColumn();
        DrawLaneRuler();
    }

    /// <summary>Draws one track row; returns the screen Y of its first cell (to measure the row pitch).</summary>
    private float DrawTrackEntry(EditableTrack track, int index, float rowHeight)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
        using var id = ImRaii.PushId(index);

        var isFocused = _selectedTrackIndex == index;
        var isEditingThis = _editingTrack == track;
        var displayState = (_previewTracks != null && index < _previewTracks.Length) ? _previewTracks[index] : null;
        var muted = displayState is { Visible: false };
        var style = ImGui.GetStyle();
        var scale = ImGuiHelpers.GlobalScale;

        if (isFocused)
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(Style.Components.ButtonBlueHovered with { W = 0.35f }));

        // ---- Checkbox column
        ImGui.TableNextColumn();
        var rowTop = ImGui.GetCursorScreenPos().Y;
        if (!track.IsConductorTrack)
        {
            bool isChecked = _checkedTrackIndices.Contains(index);
            if (ImGui.Checkbox("##trkChk", ref isChecked))
                SetTrackChecked(index, isChecked, ImGui.GetIO().KeyShift);
            ImUi.ToolTip(MidiEditorOperationHelp.TrackChecked);
        }

        // ---- Track column: a full-row selectable underneath, then the row content on top of it
        ImGui.TableNextColumn();
        var cellStart = ImGui.GetCursorPos();
        var rowMinScreen = ImGui.GetCursorScreenPos();
        var cellWidth = ImGui.GetContentRegionAvail().X;

        if (isFocused)
        {
            // focus bar on the left edge of the track cell
            var color = displayState != null ? displayState.AutoColorU32 : ImGui.GetColorU32(ImGuiCol.CheckMark);
            ImGui.GetWindowDrawList().AddRectFilled(
                rowMinScreen - new Vector2(style.CellPadding.X, 0f),
                rowMinScreen + new Vector2(-style.CellPadding.X + 3f * scale, rowHeight),
                color);
        }

        using (ImRaii.PushColor(ImGuiCol.Header, new Vector4(0f, 0f, 0f, 0f))
            .Push(ImGuiCol.HeaderHovered, Style.Components.FrameBgHovered with { W = 0.35f })
            .Push(ImGuiCol.HeaderActive, Style.Components.FrameBgActive with { W = 0.45f }))
        {
            if (ImGui.Selectable("##trackRow", false, ImGuiSelectableFlags.AllowItemOverlap, new Vector2(cellWidth, rowHeight)))
                SelectTrack(index);
        }

        var rowHovered = ImGui.IsItemHovered();
        if (rowHovered && !isEditingThis && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            ImUi.ToolTip(MidiEditorOperationHelp.TrackRow);
        if (rowHovered && !track.IsConductorTrack && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            BeginTrackNameEdit(track);

        ImGui.OpenPopupOnItemClick("##TrackContextMenu", ImGuiPopupFlags.MouseButtonRight);
        DrawTrackDragAndDrop(track, index, isEditingThis);
        DrawTrackContextMenu(track, index);

        // Row content
        ImGui.SetCursorPos(cellStart);
        DrawTrackRowContent(track, index, displayState, isFocused, isEditingThis, muted, cellWidth, rowHeight, rowHovered);

        // ---- Lane column
        ImGui.TableNextColumn();
        DrawTrackLane(track, index, displayState, isFocused, rowHeight);
        return rowTop;
    }

    private void DrawTrackRowContent(
        EditableTrack track,
        int index,
        TrackDisplayState? displayState,
        bool isFocused,
        bool isEditingThis,
        bool muted,
        float cellWidth,
        float rowHeight,
        bool rowHovered)
    {
        var style = ImGui.GetStyle();
        var scale = ImGuiHelpers.GlobalScale;
        var startX = ImGui.GetCursorPosX();
        var lineY = ImGui.GetCursorPosY();
        var rightEdge = startX + cellWidth;

        // number
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushColor(ImGuiCol.Text, Style.Components.TextDisabled))
            ImGui.TextUnformatted(GetCachedTrackDisplayNumber(index));
        ImGui.SameLine();

        // instrument icon (opens the instrument picker)
        if (DrawTrackNameInstrumentPicker(track, index))
            ImGui.SameLine();

        // trailing buttons: M S ghost delete
        var buttonsWidth = 0f;
        if (!track.IsConductorTrack && displayState != null)
        {
            var mW = ImGui.CalcTextSize("M").X + 8f * scale;
            var sW = ImGui.CalcTextSize("S").X + 8f * scale;
            var ghostW = ImUi.GetIconButtonWidth(FontAwesomeIcon.Eye);
            var delW = ImUi.GetIconButtonWidth(FontAwesomeIcon.Times);
            buttonsWidth = mW + sW + ghostW + delW + style.ItemSpacing.X * 4f;
            if (_compactTrackRows)
                buttonsWidth += ImGui.GetFrameHeight() + style.ItemSpacing.X; // diagnostics icon
        }

        var nameX = ImGui.GetCursorPosX();
        var nameWidth = MathF.Max(20f * scale, rightEdge - nameX - buttonsWidth - style.ItemSpacing.X);

        if (isEditingThis)
        {
            DrawInlineTrackNameInput(nameWidth);
        }
        else
        {
            var nameColor = track.IsConductorTrack
                ? Style.Colors.Blue
                : muted
                    ? Vector4.Lerp(Style.Components.TextDisabled, Style.Components.Text, 0.35f)
                    : isFocused ? Style.Components.Text : Vector4.Lerp(Style.Components.TextDisabled, Style.Components.Text, 0.85f);
            ImGui.AlignTextToFramePadding();
            using (ImRaii.PushColor(ImGuiCol.Text, nameColor))
            {
                var clipMin = ImGui.GetCursorScreenPos();
                ImGui.PushClipRect(clipMin, clipMin + new Vector2(nameWidth, rowHeight), true);
                ImGui.TextUnformatted(track.DisplayName);
                ImGui.PopClipRect();
            }
        }

        if (!track.IsConductorTrack && displayState != null)
        {
            ImGui.SameLine(MathF.Max(nameX + nameWidth + style.ItemSpacing.X, rightEdge - buttonsWidth + style.ItemSpacing.X));
            ImGui.SetCursorPosY(lineY);

            if (_compactTrackRows)
            {
                DrawTrackDiagnosticsIndicator(track);
                ImGui.SameLine();
            }

            DrawTrackRowButtons(index, displayState, rowHovered);
        }

        // second line: channel, note count, diagnostics
        if (!_compactTrackRows)
        {
            ImGui.SetCursorPos(new Vector2(nameX, lineY + ImGui.GetFrameHeight() - style.FramePadding.Y));
            if (track.IsConductorTrack)
            {
                ImGui.TextDisabled("Tempo and time signature");
            }
            else
            {
                var analysis = GetTrackAnalysis(track);
                var notes = analysis?.NoteCount ?? 0;
                var subtitle = muted
                    ? $"{FormatTrackChannelLabel(track.Channel)} · {notes} notes · muted"
                    : $"{FormatTrackChannelLabel(track.Channel)} · {notes} notes";
                ImGui.TextDisabled(subtitle);
                if (_trackDiagnosticsStringsByIndex.TryGetValue(track.Index, out var diag) && diag.Warnings.Count > 0)
                {
                    ImGui.SameLine();
                    DrawTrackDiagnosticsIcon(track);
                }
            }
        }
    }

    private void DrawTrackRowButtons(int index, TrackDisplayState displayState, bool rowHovered)
    {
        using var framePadding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(4f * ImGuiHelpers.GlobalScale, ImGui.GetStyle().FramePadding.Y));
        var transparent = new Vector4(0f, 0f, 0f, 0f);

        var muted = !displayState.Visible;
        using (ImRaii.PushColor(ImGuiCol.Button, muted ? Style.Colors.Red with { W = 0.75f } : transparent)
            .Push(ImGuiCol.Text, muted ? Vector4.One : Style.Components.TextDisabled))
        {
            if (ImGui.Button("M##mute"))
                ToggleTrackMute(index);
        }
        ImUi.ToolTip(MidiEditorOperationHelp.TrackMute);

        ImGui.SameLine();
        var solo = displayState.IsSolo;
        using (ImRaii.PushColor(ImGuiCol.Button, solo ? Style.Colors.Yellow with { W = 0.8f } : transparent)
            .Push(ImGuiCol.Text, solo ? new Vector4(0f, 0f, 0f, 1f) : Style.Components.TextDisabled))
        {
            if (ImGui.Button("S##solo"))
                ToggleTrackSolo(index);
        }
        ImUi.ToolTip(MidiEditorOperationHelp.TrackSolo);

        ImGui.SameLine();
        var ghost = displayState.ShowGhost;
        var isFocused = index == _selectedTrackIndex;
        using (ImRaii.PushColor(ImGuiCol.Button, ghost ? Style.Components.ButtonBlueNormal : transparent)
            .Push(ImGuiCol.Text, ghost ? Vector4.One : rowHovered ? Style.Components.TextDisabled : transparent))
        using (ImRaii.Disabled(isFocused))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Eye, "##ghost", MidiEditorOperationHelp.TrackGhost))
                displayState.ShowGhost = !displayState.ShowGhost;
        }

        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Button, transparent)
            .Push(ImGuiCol.Text, rowHovered ? Style.Colors.Red : transparent))
        {
            if (ImUi.GuardIconButton(FontAwesomeIcon.Times, "##delTrack", tooltip: MidiEditorOperationHelp.TrackDelete))
            {
                var result = _editorCommandExecutor.Execute(
                    new DeleteTracksCommand(),
                    CreateEditorCommandContext(),
                    new DeleteTracksOptions(new[] { index }));
                if (result.Succeeded)
                    ApplyEditorCommandRefreshHints();
            }
        }
    }

    private void SetTrackChecked(int index, bool isChecked, bool range)
    {
        if (range && _lastCheckedTrackIndex >= 0 && _file != null)
        {
            var (from, to) = _lastCheckedTrackIndex < index ? (_lastCheckedTrackIndex, index) : (index, _lastCheckedTrackIndex);
            for (var i = from; i <= to && i < _file.Tracks.Count; i++)
            {
                if (_file.Tracks[i].IsConductorTrack) continue;
                if (isChecked) _checkedTrackIndices.Add(i);
                else _checkedTrackIndices.Remove(i);
            }
        }
        else if (isChecked)
        {
            _checkedTrackIndices.Add(index);
        }
        else
        {
            _checkedTrackIndices.Remove(index);
        }

        _lastCheckedTrackIndex = index;
    }

    private void DrawTrackDragAndDrop(EditableTrack track, int index, bool isEditing)
    {
        if (track.IsConductorTrack || isEditing)
            return;

        if (ImGui.BeginDragDropSource())
        {
            unsafe
            {
                int from = index;
                ImGui.SetDragDropPayload("DND_MIDI_TRACK",
                    new ReadOnlySpan<byte>(&from, sizeof(int)), ImGuiCond.None);
            }
            ImGui.Text($"Track {GetCachedTrackDisplayNumber(index)}: {track.DisplayName}");
            ImGui.EndDragDropSource();
        }

        using (ImRaii.PushColor(ImGuiCol.DragDropTarget, Style.Components.DragDropTarget))
        {
            if (!ImGui.BeginDragDropTarget())
                return;

            var payload = ImGui.AcceptDragDropPayload("DND_MIDI_TRACK");
            if (!payload.IsNull && payload.IsDelivery())
            {
                int fromIdx;
                unsafe { fromIdx = *(int*)payload.Data; }
                if (fromIdx != index)
                {
                    var result = _editorCommandExecutor.Execute(
                        new ReorderTrackCommand(),
                        CreateEditorCommandContext(),
                        new ReorderTrackOptions(fromIdx, index));
                    if (result.Succeeded)
                    {
                        if (_selectedTrackIndex == fromIdx)
                            _selectedTrackIndex = index;
                        _checkedTrackIndices.Clear();
                        ApplyEditorCommandRefreshHints();
                    }
                }
            }
            ImGui.EndDragDropTarget();
        }
    }

    // ==================== Rename ====================

    private void BeginTrackNameEdit(EditableTrack track)
    {
        _editingTrack = track;
        _editTrackName = track.Name;
        _focusTrackNameInput = true;
    }

    /// <summary>Plain text rename in the row: Enter or clicking away saves, Esc cancels.</summary>
    private void DrawInlineTrackNameInput(float width)
    {
        if (_focusTrackNameInput)
        {
            ImGui.SetKeyboardFocusHere();
            _focusTrackNameInput = false;
        }

        ImGui.SetNextItemWidth(width);
        var enter = ImGui.InputText("##inlineTrackName", ref _editTrackName, 256,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        ImUi.ToolTip(MidiEditorOperationHelp.InspectorName);

        if (ImGui.IsItemActive() && ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            _editingTrack = null;
            return;
        }

        if (enter || ImGui.IsItemDeactivated())
            SaveTrackName();
    }

    private void SaveTrackName()
    {
        if (_editingTrack == null) return;
        var track = _editingTrack;
        _editingTrack = null;

        var newName = _editTrackName.Trim();
        if (track.Name == newName)
            return;

        var result = _editorCommandExecutor.Execute(
            new RenameTrackCommand(),
            CreateEditorCommandContext(),
            new RenameTrackOptions(track.Index, newName));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    // ==================== Channel / diagnostics ====================

    private void DrawTrackChannelPicker(EditableTrack track, int index, float width)
    {
        string chPopupId = $"##chPop_{index}";
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo(chPopupId, FormatTrackChannelLabel(track.Channel)))
        {
            for (int c = 0; c < 16; c++)
            {
                var optionLabel = $"{FormatTrackChannelLabel(c)}{(c + 1 == 10 ? " (Drums)" : "")}##chOpt_{index}_{c}";
                if (ImGui.Selectable(optionLabel, track.Channel == c) && track.Channel != c)
                {
                    var result = _editorCommandExecutor.Execute(
                        new SetTrackChannelCommand(),
                        CreateEditorCommandContext(),
                        new SetTrackChannelOptions(index, c));
                    if (result.Succeeded)
                        ApplyEditorCommandRefreshHints();
                }
                if (track.Channel == c) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        ImUi.ToolTip(MidiEditorOperationHelp.TrackChangeChannel);
    }

    private static string FormatTrackChannelLabel(int zeroBasedChannel)
        => $"Ch {zeroBasedChannel + 1:00}";

    private void DrawTrackDiagnosticsIndicator(EditableTrack track)
    {
        if (track.IsConductorTrack) return;
        ImGui.AlignTextToFramePadding();
        DrawTrackDiagnosticsIcon(track);
    }

    private void DrawTrackDiagnosticsIcon(EditableTrack track)
    {
        var analysis = GetTrackAnalysis(track);
        if (analysis == null) return;

        if (!_trackDiagnosticsStringsByIndex.TryGetValue(track.Index, out var strings))
            return;

        ImUi.TextIcon(FontAwesomeIcon.InfoCircle, strings.Warnings.Count > 0 ? Style.Colors.Yellow : Style.Colors.Gray);
        ImUi.ToolTip(string.Join("\n", strings.TooltipLines));
    }

    private MidiForgeTrackAnalysis? GetTrackAnalysis(EditableTrack track)
    {
        if (_file == null) return null;

        if (!ReferenceEquals(_trackDiagnosticsFile, _file)
            || _trackDiagnosticsVersion != _file.Version
            || _trackDiagnosticsTrackCount != _file.Tracks.Count)
        {
            RefreshTrackDiagnosticsCache();
        }

        return _trackDiagnosticsByIndex.TryGetValue(track.Index, out var diagnostics)
            ? diagnostics
            : null;
    }

    private void RefreshTrackDiagnosticsCache()
    {
        if (_file == null)
        {
            _trackDiagnosticsFile = null;
            _trackDiagnosticsVersion = -1;
            _trackDiagnosticsTrackCount = -1;
            _trackDiagnosticsByIndex = new Dictionary<int, MidiForgeTrackAnalysis>();
            _trackDiagnosticsStringsByIndex = new Dictionary<int, (IReadOnlyList<string>, IReadOnlyList<string>)>();
            return;
        }

        _trackDiagnosticsFile = _file;
        _trackDiagnosticsVersion = _file.Version;
        _trackDiagnosticsTrackCount = _file.Tracks.Count;
        RebuildTrackDisplayNumbers();

        var analysisDict = new Dictionary<int, MidiForgeTrackAnalysis>();
        var stringsDict = new Dictionary<int, (IReadOnlyList<string>, IReadOnlyList<string>)>();
        var mapProvider = CreateEditorMidiMapProvider();

        foreach (var track in _file.Tracks)
        {
            var notes = track.Chunk.GetNotes().ToArray();
            var analysis = MidiForgeAnalysis.AnalyzeTrack(track, notes);
            analysisDict[track.Index] = analysis;
            var warnings = MidiForgeAnalysis.GetTrackDiagnostics(analysis, mapProvider);
            var tooltipLines = MidiForgeAnalysis.GetTrackDiagnosticTooltipLines(analysis, mapProvider);
            stringsDict[track.Index] = (warnings, tooltipLines);
        }

        _trackDiagnosticsByIndex = analysisDict;
        _trackDiagnosticsStringsByIndex = stringsDict;
    }

    // ==================== Instrument icon / picker ====================

    private bool DrawTrackNameInstrumentPicker(EditableTrack track, int index, float iconScale = TrackIconScale)
    {
        if (!TryResolveTrackInstrumentIcon(track, index, out var iconId, out var instrumentName))
            return false;

        var iconSize = new Vector2(ImGui.GetFrameHeight() * iconScale);
        _frameQuickPickerOptions ??= MidiEditorTrackNameOptions.GetQuickPickerOptions(GetTrackNameOptions());
        _framePickerItems ??= BuildTrackNamePickerItems(_frameQuickPickerOptions);
        var items = _framePickerItems;
        if (items.Count == 0)
        {
            DalamudApi.TextureProvider.DrawIcon(iconId, iconSize);
            if (ImGui.IsItemHovered())
                ImUi.ToolTip(BuildTrackInstrumentIconTooltip(instrumentName, includePickerHelp: false));
            return true;
        }

        if (ImUi.IconGridPicker(
                $"##TrackNameInstrumentPopup_{index}",
                iconId,
                BuildTrackInstrumentIconTooltip(instrumentName, includePickerHelp: true),
                items,
                out var selectedValue,
                iconSize))
        {
            var selectedIndex = (int)selectedValue;
            if ((uint)selectedIndex < (uint)_frameQuickPickerOptions.Count)
                RenameTrackFromInstrumentPicker(index, _frameQuickPickerOptions[selectedIndex].DisplayName);
        }

        return true;
    }

    private bool TryResolveTrackInstrumentIcon(
        EditableTrack track,
        int index,
        out uint iconId,
        out string instrumentName)
    {
        iconId = MidiEditorTrackNameOptions.DefaultIconId;
        instrumentName = string.Empty;

        if (track.IsConductorTrack ||
            InstrumentHelper.Instruments == null ||
            InstrumentHelper.Instruments.Length == 0)
        {
            return false;
        }

        var instrumentId = _playbackPreview.GetResolvedInstrumentIdForTrack(index, track.Channel);
        if (instrumentId == null ||
            instrumentId == 0 ||
            instrumentId.Value >= (uint)InstrumentHelper.Instruments.Length)
        {
            return true;
        }

        var instrument = InstrumentHelper.Instruments[(int)instrumentId.Value];
        iconId = instrument.IconId;
        instrumentName = instrument.TrackName;
        return true;
    }

    private static string BuildTrackInstrumentIconTooltip(string instrumentName, bool includePickerHelp)
    {
        var text = string.IsNullOrWhiteSpace(instrumentName)
            ? MidiEditorOperationHelp.TrackUnknownInstrument
            : instrumentName;

        return includePickerHelp
            ? $"{text}\n{MidiEditorOperationHelp.TrackPickInstrumentName}"
            : text;
    }

    private static IReadOnlyList<IconPickerItem> BuildTrackNamePickerItems(
        IReadOnlyList<MidiEditorTrackNameOption> options)
    {
        var items = new List<IconPickerItem>(options.Count);
        for (var i = 0; i < options.Count; i++)
        {
            var option = options[i];
            var instrumentId = option.PickerInstrumentId.GetValueOrDefault();
            items.Add(new IconPickerItem(
                (uint)i,
                option.IconId,
                option.DisplayName,
                InstrumentPicker.IsGroupBreak(instrumentId)));
        }

        return items;
    }

    /// <summary>Renames the track to the picked instrument, keeping the name's octave suffix.</summary>
    private void RenameTrackFromInstrumentPicker(int trackIndex, string pickedName)
    {
        if (_file == null || (uint)trackIndex >= (uint)_file.Tracks.Count)
            return;

        var trackName = MidiEditorTrackNaming.WithPickedInstrument(pickedName, _file.Tracks[trackIndex].Name);
        RenameTrack(trackIndex, trackName);
    }

    private void RenameTrack(int trackIndex, string trackName)
    {
        if (_file == null || (uint)trackIndex >= (uint)_file.Tracks.Count)
            return;

        if (string.Equals(_file.Tracks[trackIndex].Name, trackName, StringComparison.Ordinal))
            return;

        var result = _editorCommandExecutor.Execute(
            new RenameTrackCommand(),
            CreateEditorCommandContext(),
            new RenameTrackOptions(trackIndex, trackName));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    // ==================== Display numbers ====================

    internal static string GetTrackDisplayNumber(IReadOnlyList<EditableTrack> tracks, int index)
    {
        if ((uint)index >= (uint)tracks.Count)
            return "--";

        if (tracks[index].IsConductorTrack)
            return "00";

        var playableIndex = 0;
        for (var i = 0; i <= index; i++)
        {
            if (!tracks[i].IsConductorTrack)
                playableIndex++;
        }

        return $"{playableIndex:00}";
    }

    private void RebuildTrackDisplayNumbers()
    {
        if (_file == null)
        {
            _trackDisplayNumbers = null;
            return;
        }

        var numbers = new string[_file.Tracks.Count];
        int playableIndex = 0;
        for (int i = 0; i < _file.Tracks.Count; i++)
        {
            if (_file.Tracks[i].IsConductorTrack)
                numbers[i] = "00";
            else
                numbers[i] = $"{++playableIndex:00}";
        }

        _trackDisplayNumbers = numbers;
    }

    private string GetCachedTrackDisplayNumber(int index)
    {
        if (_trackDisplayNumbers != null && (uint)index < (uint)_trackDisplayNumbers.Length)
            return _trackDisplayNumbers[index];
        return "--";
    }

    // ==================== Context menu ====================

    private void DrawTrackContextMenu(EditableTrack track, int index)
    {
        using var popup = ImUi.Popup("##TrackContextMenu");
        if (!popup) return;

        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonInfoNormal)
            .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonInfoNormal)
            .Push(ImGuiCol.ButtonActive, Style.Components.ButtonInfoNormal))
        {
            ImGui.Button(track.DisplayName, new Vector2(-1, 0));
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Rename", default, false, !track.IsConductorTrack && _editingTrack == null))
            BeginTrackNameEdit(track);

        if (ImGui.MenuItem("Add Blank Track After", default, false, !track.IsConductorTrack))
            AddBlankTrackAfter(index);

        if (ImGui.MenuItem("Clone Track", default, false, !track.IsConductorTrack))
        {
            var result = _editorCommandExecutor.Execute(
                new CloneTracksCommand(),
                CreateEditorCommandContext(),
                new CloneTracksOptions(new[] { index }));
            if (result.Succeeded)
                ApplyEditorCommandRefreshHints();
        }

        DrawDeleteTrackMenuItem(index, track);

        var displayState = (_previewTracks != null && index < _previewTracks.Length) ? _previewTracks[index] : null;
        if (displayState != null && !track.IsConductorTrack)
        {
            ImGui.Separator();
            if (ImGui.MenuItem("Mute", default, !displayState.Visible))
                ToggleTrackMute(index);
            if (ImGui.MenuItem("Solo", default, displayState.IsSolo))
                ToggleTrackSolo(index);
            if (ImGui.MenuItem("Ghost Notes", default, displayState.ShowGhost, index != _selectedTrackIndex))
                displayState.ShowGhost = !displayState.ShowGhost;
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Split by Channel", default, false, track.HasMultipleChannels))
        {
            var result = _editorCommandExecutor.Execute(
                new SplitTrackByChannelCommand(),
                CreateEditorCommandContext(),
                new SplitTrackByChannelOptions(index));
            if (result.Succeeded)
                ApplyEditorCommandRefreshHints();
        }

        if (ImGui.MenuItem("Transpose Up 1 Octave", default, false, !track.IsConductorTrack))
            TransposeTrackFromContextMenu(index, 12);

        if (ImGui.MenuItem("Transpose Down 1 Octave", default, false, !track.IsConductorTrack))
            TransposeTrackFromContextMenu(index, -12);
    }

    private void DrawDeleteTrackMenuItem(int index, EditableTrack track)
    {
        if (track.IsConductorTrack)
        {
            ImGui.MenuItem("Delete Track", default, false, false);
            return;
        }

        if (ImUi.GuardMenuItem("Delete Track"))
        {
            var result = _editorCommandExecutor.Execute(
                new DeleteTracksCommand(),
                CreateEditorCommandContext(),
                new DeleteTracksOptions(new[] { index }));

            if (result.Succeeded)
                ApplyEditorCommandRefreshHints();
        }
    }

    private void TransposeTrackFromContextMenu(int trackIndex, int semitones)
    {
        var result = _editorCommandExecutor.Execute(
            new TransposeTracksCommand(),
            CreateEditorCommandContext(),
            new TransposeTracksOptions(new[] { trackIndex }, semitones));

        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }
}
