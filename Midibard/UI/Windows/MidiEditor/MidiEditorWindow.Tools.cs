using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl.Editing.Commands.Note;

namespace MidiBard;

/// <summary>
/// Mouse tools of the piano roll (Logic style): one tool for the left button and one for the right button.
/// Middle drag and Space+drag always pan; Alt turns the left pointer into the pencil and the right button into the
/// eraser.
/// </summary>
internal partial class MidiEditorWindow
{
    private EditorMouseTool _leftTool = EditorMouseTool.Pointer;
    private EditorMouseTool _rightTool = EditorMouseTool.ContextMenu;
    private ImGuiMouseButton _dragButton = ImGuiMouseButton.Left;

    private bool IsRightToolContextMenu()
        => _rightTool == EditorMouseTool.ContextMenu && !ImGui.GetIO().KeyAlt;

    private EditorMouseTool GetToolForButton(ImGuiMouseButton button, bool altHeld, bool spaceHeld)
    {
        if (spaceHeld)
            return EditorMouseTool.Hand;

        if (button == ImGuiMouseButton.Right)
            return altHeld ? EditorMouseTool.Eraser : _rightTool;

        return altHeld && _leftTool == EditorMouseTool.Pointer ? EditorMouseTool.Pencil : _leftTool;
    }

    private static EditorHitZone ToEditorHitZone(NoteHitZone zone) => zone switch
    {
        NoteHitZone.Body => EditorHitZone.Body,
        NoteHitZone.StartResize => EditorHitZone.StartEdge,
        NoteHitZone.EndResize => EditorHitZone.EndEdge,
        _ => EditorHitZone.None,
    };

    private void UpdateCanvasHoverCursor(PianoRenderContext ctx, Vector2 mousePos, bool spaceHeld)
    {
        if (IsMouseNearPlaybackLine(ctx, mousePos))
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            return;
        }

        var tool = GetToolForButton(ImGuiMouseButton.Left, ImGui.GetIO().KeyAlt, spaceHeld);
        var (_, zone) = HitTestNote(mousePos);
        var cursor = MidiEditorToolMapping.Resolve(tool, ToEditorHitZone(zone)) switch
        {
            EditorToolAction.Pan => ImGuiMouseCursor.Hand,
            EditorToolAction.Move => ImGuiMouseCursor.ResizeAll,
            EditorToolAction.ResizeStart or EditorToolAction.ResizeEnd => ImGuiMouseCursor.ResizeEw,
            EditorToolAction.Erase when zone == NoteHitZone.None => ImGuiMouseCursor.NotAllowed,
            _ => ImGuiMouseCursor.Arrow,
        };
        ImGui.SetMouseCursor(cursor);
    }

    private void StartToolAction(EditorToolAction action, PianoRenderContext ctx, Vector2 mousePos, int hitIdx, bool ctrlHeld)
    {
        switch (action)
        {
            case EditorToolAction.Move when ctrlHeld && hitIdx >= 0:
                // Ctrl+click note: toggle selection
                if (!_selectedEventIndices.Remove(hitIdx))
                    _selectedEventIndices.Add(hitIdx);
                break;

            case EditorToolAction.Move when hitIdx >= 0:
                if (!_selectedEventIndices.Contains(hitIdx))
                {
                    _selectedEventIndices.Clear();
                    _selectedEventIndices.Add(hitIdx);
                    TriggerScrollToEvent(hitIdx);
                }
                SnapshotPreDragState();
                BeginEditorCommandGesture();
                _dragAnchorIdx = hitIdx;
                _dragOriginSeconds = ctx.ScreenXToTime(mousePos.X);
                _dragOriginNoteOffset = ctx.View.TopNote - (mousePos.Y - ctx.Y) / ctx.View.NoteHeight;
                _editorDragMode = EditorDragMode.Move;
                break;

            case EditorToolAction.ResizeStart or EditorToolAction.ResizeEnd when hitIdx >= 0:
                if (!_selectedEventIndices.Contains(hitIdx))
                {
                    _selectedEventIndices.Clear();
                    _selectedEventIndices.Add(hitIdx);
                }
                SnapshotPreDragState();
                BeginEditorCommandGesture();
                _dragAnchorIdx = hitIdx;
                _dragOriginSeconds = ctx.ScreenXToTime(mousePos.X);
                _resizeFromStart = action == EditorToolAction.ResizeStart;
                _editorDragMode = EditorDragMode.Resize;
                break;

            case EditorToolAction.BoxSelect:
                // Click on empty space with the pointer: box select; Ctrl adds to the selection.
                _boxSelectInitialSelection = ctrlHeld
                    ? new HashSet<int>(_selectedEventIndices)
                    : new HashSet<int>();
                if (!ctrlHeld)
                    _selectedEventIndices.Clear();
                _boxSelectA = _boxSelectB = mousePos;
                _editorDragMode = EditorDragMode.BoxSelect;
                break;

            case EditorToolAction.Draw:
                BeginPencilNote(ctx, mousePos);
                break;

            case EditorToolAction.Erase:
                BeginEditorCommandGesture();
                EraseNoteAt(mousePos);
                _editorDragMode = EditorDragMode.Erase;
                break;

            case EditorToolAction.Pan:
                _editorDragMode = EditorDragMode.Pan;
                break;
        }
    }

    // ==================== Pencil ====================

    /// <summary>Note values of the pencil's "Note" combo (1/N note); 0 is the grid step.</summary>
    private static readonly int[] PencilNoteValues = [0, 1, 2, 4, 8, 16, 32, 64];

    /// <summary>
    /// The length of a new pencil note: the last note drawn or resized, the note value picked in the top bar (dotted:
    /// x1.5, triplet: x2/3), or the grid step.
    /// </summary>
    private long GetPencilNoteLengthTicks(long tick, TempoMap tmap, int ppqn)
    {
        if (_pencilUseLastLength && _lastNoteLengthTicks > 0)
            return _lastNoteLengthTicks;

        if (!_pencilUseLastLength && _pencilNoteValue > 0)
        {
            double length = ppqn * 4.0 / _pencilNoteValue;
            if (_pencilDotted) length *= 1.5;
            if (_pencilTriplet) length *= 2.0 / 3.0;
            return Math.Max(1, (long)Math.Round(length));
        }

        var grid = GetGridStepTicks(tick, tmap);
        return grid > 0 ? grid : Math.Max(1, ppqn / 4);
    }

    private void BeginPencilNote(PianoRenderContext ctx, Vector2 mousePos)
    {
        if (_file == null || _selectedTrackIndex < 0 || _selectedTrackIndex >= _file.Tracks.Count)
            return;

        var track = _file.Tracks[_selectedTrackIndex];
        if (track.Events == null || track.IsConductorTrack)
            return;

        var tmap = _file.TempoMap;
        int noteNum = Math.Clamp((int)Math.Ceiling(ctx.View.TopNote - (mousePos.Y - ctx.Y) / ctx.View.NoteHeight), 0, 127);
        double sec = ctx.ScreenXToTime(mousePos.X);
        long tick = TimeConverter.ConvertFrom(new MetricTimeSpan((long)(Math.Max(0.0, sec) * 1_000_000.0)), tmap);
        tick = SnapTickToGrid(tick, tmap);

        // Block insertion if the click lands inside an existing same-pitch note.
        if (InsertNoteCommand.FindOverlapEndTick(track.Events, noteNum, tick) != tick)
            return;

        int ppqn = _file.Source.TimeDivision is TicksPerQuarterNoteTimeDivision td ? td.TicksPerQuarterNote : 480;
        long duration = GetPencilNoteLengthTicks(tick, tmap, ppqn);

        // Check if the initial duration would overlap the next same-pitch note
        long nextStart = InsertNoteCommand.FindNextNoteStartAfter(track.Events, null, noteNum, tick);
        // Store the max allowed duration so PencilDraw drag cannot re-introduce overlap
        _pencilNoteMaxDur = nextStart == long.MaxValue ? long.MaxValue : nextStart - tick;
        if (nextStart < tick + duration)
            duration = _pencilAutoTrim ? nextStart - tick : 0; // trim to fit, or refuse to insert

        if (duration <= 0)
            return;

        BeginEditorCommandGesture();
        _pencilNoteStartTick = tick;
        _pencilDragOriginSec = sec;
        var insertResult = _editorCommandExecutor.Execute(
            new InsertNoteCommand(),
            CreateEditorCommandContext(),
            new InsertNoteOptions(
                _selectedTrackIndex,
                tick,
                noteNum,
                80,
                duration,
                PreventOverlap: true,
                TrimToFit: _pencilAutoTrim));
        var insertedIdx = insertResult.Result?.Value.InsertedEventIndex ?? -1;
        _pencilDragEvent = insertedIdx >= 0 && insertedIdx < track.Events.Count
            ? track.Events[insertedIdx]
            : null;

        if (insertResult.Succeeded && insertResult.Changed && _pencilDragEvent != null)
        {
            track.RefreshEventMetricTimes(_file.TempoMap);
            // Shift any selected indices that were pushed back by the insertion
            if (insertedIdx >= 0 && _selectedEventIndices.Count > 0)
            {
                var shifted = new HashSet<int>();
                foreach (var selIdx in _selectedEventIndices)
                    shifted.Add(selIdx >= insertedIdx ? selIdx + 1 : selIdx);
                _selectedEventIndices.Clear();
                _selectedEventIndices.UnionWith(shifted);
            }
            _editorDragMode = EditorDragMode.PencilDraw;
        }
        else
        {
            _pencilDragEvent = null;
            CancelEditorCommandGesture();
        }
    }

    private void RememberResizedNoteLength()
    {
        var events = CurrentEvents;
        if (events == null) return;
        foreach (var idx in _preDragSnapshot.Keys)
        {
            if ((uint)idx < (uint)events.Count && events[idx].NoteOffSource != null)
            {
                _lastNoteLengthTicks = events[idx].DurationTicks;
                return;
            }
        }
    }

    // ==================== Eraser ====================

    /// <summary>Deletes the focused track's note under the mouse, if any (used by the eraser press and drag).</summary>
    private void EraseNoteAt(Vector2 mousePos)
    {
        var (hitIdx, _) = HitTestNote(mousePos);
        var noteKey = TryCreateNoteSelectionKey(hitIdx);
        if (!noteKey.HasValue || _file == null || _selectedTrackIndex < 0 || _selectedTrackIndex >= _file.Tracks.Count)
            return;

        var track = _file.Tracks[_selectedTrackIndex];
        if (track.Events == null || hitIdx >= track.Events.Count)
            return;

        var result = _editorCommandExecutor.Execute(
            new DeleteNoteCommand(),
            CreateEditorCommandContext(),
            new DeleteNoteOptions(_selectedTrackIndex, noteKey.Value));
        if (!result.Succeeded || !result.Changed)
            return;

        _selectedEventIndices.Remove(hitIdx);
        // Shift selection indices down for all notes after the deleted one
        var shiftedDown = new HashSet<int>();
        foreach (var selIdx in _selectedEventIndices)
            shiftedDown.Add(selIdx > hitIdx ? selIdx - 1 : selIdx);
        _selectedEventIndices.Clear();
        _selectedEventIndices.UnionWith(shiftedDown);

        // The hit list still points at the old indices: drop it so the drag cannot hit a stale entry this frame.
        _noteHitList.Clear();
        ApplyEditorCommandRefreshHints();
    }

    // ==================== Wheel ====================

    /// <summary>
    /// Wheel scrolls the pitch, Shift+wheel scrolls the time, Ctrl+wheel zooms the time and Alt+wheel zooms the
    /// pitch, around the mouse.
    /// </summary>
    private void HandleCanvasWheel(PianoRenderContext ctx, ImGuiIOPtr io)
    {
        var wheel = io.MouseWheel;
        var mouse = io.MousePos;

        if (io.KeyCtrl)
        {
            var mouseTime = ctx.ScreenXToTime(mouse.X);
            var newPps = Math.Clamp(_previewState.TimePixelsPerSecond * MathF.Pow(1.15f, wheel), 5f, 700f);
            _previewState.TimePixelsPerSecond = newPps;
            SetPreviewCameraTime(mouseTime - (mouse.X - ctx.X) / newPps);
        }
        else if (io.KeyAlt)
        {
            var mouseNote = ctx.View.TopNote - (mouse.Y - ctx.Y) / ctx.View.NoteHeight;
            var newHeight = Math.Clamp(_previewState.NoteMinHeight * MathF.Pow(1.1f, wheel), 4f, 200f);
            _previewState.NoteMinHeight = newHeight;
            _previewState.CameraTopNote = mouseNote + (mouse.Y - ctx.Y) / newHeight;
            ClampPreviewCamera(ctx);
        }
        else if (io.KeyShift)
        {
            SetPreviewCameraTime(_previewState.CameraTime - wheel * ctx.Width / ctx.View.PixelsPerSecond * 0.1);
        }
        else
        {
            _previewState.CameraTopNote += wheel * 3f;
            ClampPreviewCamera(ctx);
        }
    }

    // ==================== Tool menus and shortcuts ====================

    private void DrawToolSelectors()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Mouse");
        ImGui.SameLine();
        DrawToolCombo("##leftTool", FontAwesomeIcon.MousePointer, MidiEditorOperationHelp.LeftTool, ref _leftTool,
            MidiEditorToolMapping.LeftTools, includePencilOptions: true);
        ImGui.SameLine();
        DrawToolCombo("##rightTool", FontAwesomeIcon.Bars, MidiEditorOperationHelp.RightTool, ref _rightTool,
            MidiEditorToolMapping.RightTools, includePencilOptions: false);
    }

    private void DrawToolCombo(
        string id,
        FontAwesomeIcon buttonLabelIcon,
        string tooltip,
        ref EditorMouseTool tool,
        EditorMouseTool[] tools,
        bool includePencilOptions)
    {
        var label = id == "##leftTool" ? "Left" : "Right";
        ImGui.SetNextItemWidth(140f * ImGuiHelpers.GlobalScale);
        using (var combo = ImRaii.Combo($"{id}", $"{label}: {MidiEditorToolMapping.GetLabel(tool)}"))
        {
            if (combo)
            {
                for (var i = 0; i < tools.Length; i++)
                {
                    var t = tools[i];
                    var shortcut = id == "##leftTool" ? $"{i + 1}" : null;
                    if (ImGui.MenuItem($"{MidiEditorToolMapping.GetLabel(t)}##{id}{i}", shortcut, tool == t))
                    {
                        tool = t;
                        PersistToolSettings();
                    }
                }

                if (includePencilOptions)
                {
                    ImGui.Separator();
                    ImGui.TextDisabled("Pencil");
                    if (ImGui.MenuItem("New note: last length used", default, _pencilUseLastLength))
                    {
                        _pencilUseLastLength = !_pencilUseLastLength;
                        PersistToolSettings();
                    }
                    ImUi.ToolTip(MidiEditorOperationHelp.PencilLength);
                    if (ImGui.MenuItem("Trim to fit the next note", default, _pencilAutoTrim))
                    {
                        _pencilAutoTrim = !_pencilAutoTrim;
                        PersistToolSettings();
                    }
                    ImUi.ToolTip(MidiEditorOperationHelp.PencilAutoTrimOn);
                }
            }
        }
        ImUi.ToolTip(tooltip);
    }

    private void PersistToolSettings()
    {
        var settings = Config.MidiEditor;
        settings.LeftTool = _leftTool;
        settings.RightTool = _rightTool;
        settings.PencilUseLastLength = _pencilUseLastLength;
        settings.PencilNoteValue = _pencilNoteValue;
        settings.PencilDotted = _pencilDotted;
        settings.PencilTriplet = _pencilTriplet;
        settings.PencilAutoTrim = _pencilAutoTrim;
        Config.PersistViewSettings();
    }

    /// <summary>
    /// Window-level shortcuts: Ctrl+O/S/Z/Y, T (tool menu at the mouse), 1-4 (left tool), Home (fit C3-C6), F1 (shortcuts).
    /// </summary>
    private void HandleGlobalEditorShortcuts()
    {
        var io = ImGui.GetIO();
        // The editor's keys reach it through _keys (read before the game, kept from it), not ImGui: Dalamud gives
        // ImGui the letter keys only while a text field is edited
        if (io.WantTextInput || _editingEvent != null || _editingTrack != null
            || !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            return;
        _keys.Capture();

        if (io.KeyCtrl)
        {
            if (_keys.Pressed(EditorKeys.O)) OpenMidiFileDialog();
            else if (_keys.Pressed(EditorKeys.S) && _file is { IsDirty: true } && !string.IsNullOrWhiteSpace(_file.FilePath)) SaveMidiFile();
            else if (_keys.Pressed(EditorKeys.Z, repeat: true) && !io.KeyShift) UndoMidiEdit();
            else if (_keys.Pressed(EditorKeys.Y, repeat: true) || (_keys.Pressed(EditorKeys.Z, repeat: true) && io.KeyShift)) RedoMidiEdit();
            return;
        }

        if (io.KeyAlt)
            return;

        if (_keys.Pressed(EditorKeys.F1))
            OpenShortcutsWindow();
        else if (_keys.Pressed(EditorKeys.T))
            ImGui.OpenPopup("##ToolQuickMenu");
        else if (_keys.Pressed(EditorKeys.Home))
            RequestPitchFit(EditorPitchViewMode.FitPlayableRange);
        else
        {
            for (var i = 0; i < MidiEditorToolMapping.LeftTools.Length; i++)
            {
                if (_keys.Pressed(EditorKeys.Digit1 + i))
                {
                    _leftTool = MidiEditorToolMapping.LeftTools[i];
                    PersistToolSettings();
                    break;
                }
            }
        }

        using var popupBorder = ImUi.PushPopupBorder();
        using var popup = ImRaii.Popup("##ToolQuickMenu");
        if (!popup) return;
        ImGui.TextDisabled("Left click tool");
        for (var i = 0; i < MidiEditorToolMapping.LeftTools.Length; i++)
        {
            var t = MidiEditorToolMapping.LeftTools[i];
            if (ImGui.MenuItem($"{MidiEditorToolMapping.GetLabel(t)}##quick{i}", $"{i + 1}", _leftTool == t))
            {
                _leftTool = t;
                PersistToolSettings();
            }
        }
    }
}
