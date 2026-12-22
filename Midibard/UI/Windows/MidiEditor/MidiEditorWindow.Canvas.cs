using System;
using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using Melanchall.DryWetMidi.Core;

using MidiBard.Control.MidiControl.Editing.Commands;
using MidiBard.Control.MidiControl.Editing.Commands.Preview;

namespace MidiBard;

/// <summary>
/// The piano roll canvas of the editor: it shows the focused track, other tracks only as ghost notes, and fits the
/// playable C3-C6 range by default.
/// </summary>
internal partial class MidiEditorWindow
{
    private enum EditorPitchViewMode
    {
        FitPlayableRange,
        FitTrackNotes,
        Free,
    }

    // View state (not operation state): pitch view, mouse tools, layout
    private EditorPitchViewMode _pitchViewMode = EditorPitchViewMode.FitPlayableRange;
    private bool _pitchFitRequested = true;
    private bool _pitchFitApplied;
    private float _pitchFitHeight;
    private float _pitchFitTop;
    private float _pitchFitNoteHeight;
    private int _lastViewStartNote;
    private int _lastViewEndNote = 127;
    private bool _anyTrackSoloed;
    private readonly MidiEditorFrameTimings _frameTimings = new();
    private bool _showFrameTimings;

    // Notes of the focused track above / below the view, cached by file version, track and visible pitch range
    private (EditableMidiFile? File, int Version, int Track, int StartNote, int EndNote, int Count) _outOfViewKey;
    private int _notesAboveView;
    private int _notesBelowView;

    private const uint PlayableBandShadeU32 = 0x66000000;
    private const uint OutOfRangeOutlineU32 = 0xFF4040FF;

    // ==================== Preview track sync ====================

    /// <summary>Rebuilds the per-track display state when the file or its content changed.</summary>
    private void SyncPreviewTracks()
    {
        if (_file == _previewFile && _file?.Version == _previewFileVersion)
            return;

        bool isNewFile = _file != _previewFile;
        var oldTracks = isNewFile ? null : _previewTracks;
        _previewFile = _file;
        _previewFileVersion = _file?.Version ?? -1;
        _laneCache.Clear();
        _laneSongPitchRange = null;

        if (_file != null)
        {
            var previewSnapshot = _previewQueryExecutor.Execute(
                new BuildPreviewSnapshotQuery(),
                CreatePreviewQueryContext(),
                new EditorOperationEmptyOptions());
            if (previewSnapshot.Succeeded)
            {
                _previewTracks = CreatePreviewTrackDisplayStates(previewSnapshot.Result!.Value);
                ApplyPreviewTrackNames(_previewTracks, _file.Tracks);
                _previewMaxTime = previewSnapshot.Result.Value.MaxTimeSeconds;
            }
            else
            {
                _previewTracks = [];
                _previewMaxTime = 10;
            }

            _previewTempoMap = _file.TempoMap;
            if (oldTracks != null && _previewTrackOrder != null)
            {
                // Match by EditableTrack reference using the PREVIOUS frame's track order,
                // so display settings survive DnD reorders (list is mutated in-place).
                var oldStateByTrack = new Dictionary<EditableTrack, TrackDisplayState>(_previewTrackOrder.Length);
                for (int i = 0; i < oldTracks.Length && i < _previewTrackOrder.Length; i++)
                    oldStateByTrack[_previewTrackOrder[i]] = oldTracks[i];

                // Undo/redo rebuilds every EditableTrack: with no reference left, match by position instead.
                var wholeListReplaced = true;
                foreach (var track in _file.Tracks)
                {
                    if (oldStateByTrack.ContainsKey(track))
                    {
                        wholeListReplaced = false;
                        break;
                    }
                }

                for (int i = 0; i < _previewTracks.Length && i < _file.Tracks.Count; i++)
                {
                    if (oldStateByTrack.TryGetValue(_file.Tracks[i], out var old)
                        || (wholeListReplaced && i < oldTracks.Length && (old = oldTracks[i]) != null))
                    {
                        _previewTracks[i].UseTrackNameTranspose = old.UseTrackNameTranspose;
                        _previewTracks[i].UseAutoAdapt = old.UseAutoAdapt;
                        _previewTracks[i].Color = old.Color;
                        _previewTracks[i].Visible = old.Visible;
                        _previewTracks[i].IsSolo = old.IsSolo;
                        _previewTracks[i].ShowGhost = old.ShowGhost;
                    }
                }

                RefreshTrackAutoColors(_previewTracks);
            }
            else
            {
                _previewState.CheckAllTracks = true;
                ApplyPersistedTrackViewSettings();
                _previewState.SelectedVoiceLimitItem = 0;
            }

            _previewTrackOrder = _file.Tracks.ToArray(); // snapshot current order for next rebuild
            RefreshSoloState();
            RefreshPreviewVoiceLimits();
            var prevPosition = _playbackPreview.PositionSeconds;
            var wasPlaying = _playbackPreview.IsPlaying;
            _playbackPreview.Prepare(_file, _previewMaxTime);
            if (wasPlaying || prevPosition > 0)
            {
                _playbackPreview.Seek(prevPosition);
                if (wasPlaying)
                    _playbackPreview.Play();
            }
        }
        else
        {
            _previewTracks = null;
            _previewTempoMap = null;
            _previewState.VoiceLimitRegions = new List<(double, double, int)>();
            _playbackPreview.Prepare(null, 0.0);
        }

        // Only reset the camera when switching to a different file: back to the start, C3-C6 in view.
        if (isNewFile)
        {
            _previewState.CameraTime = 0;
            _pitchViewMode = EditorPitchViewMode.FitPlayableRange;
            _pitchFitRequested = true;
        }
    }

    // ==================== Mute / Solo / Ghost ====================

    private void RefreshSoloState()
    {
        _anyTrackSoloed = false;
        if (_previewTracks == null) return;
        foreach (var t in _previewTracks)
        {
            if (t.IsSolo)
            {
                _anyTrackSoloed = true;
                return;
            }
        }
    }

    /// <summary>Whether a track plays in the editor preview: not muted, and soloed when any track is.</summary>
    private bool IsPreviewTrackAudible(int trackIndex)
    {
        var tracks = _previewTracks;
        if (tracks == null || (uint)trackIndex >= (uint)tracks.Length)
            return false;
        var t = tracks[trackIndex];
        return t.Visible && (!_anyTrackSoloed || t.IsSolo);
    }

    private void ToggleTrackMute(int index)
    {
        if (_previewTracks == null || (uint)index >= (uint)_previewTracks.Length) return;
        _previewTracks[index].Visible = !_previewTracks[index].Visible;
        RefreshPreviewVoiceLimits();
    }

    /// <summary>True when every playable track is muted.</summary>
    private bool AllTracksMuted()
    {
        if (_previewTracks == null || _file == null) return false;
        var any = false;
        for (int i = 0; i < _previewTracks.Length && i < _file.Tracks.Count; i++)
        {
            if (_file.Tracks[i].IsConductorTrack) continue;
            if (_previewTracks[i].Visible) return false;
            any = true;
        }
        return any;
    }

    /// <summary>Mutes every track, or unmutes every track and clears solo.</summary>
    private void SetAllTracksMuted(bool muted)
    {
        if (_previewTracks == null) return;
        foreach (var t in _previewTracks)
        {
            t.Visible = !muted;
            if (!muted) t.IsSolo = false;
        }
        RefreshSoloState();
        RefreshPreviewVoiceLimits();
    }

    /// <summary>Mutes or unmutes the given track and every track after it in the list; the conductor track is skipped.</summary>
    private void SetTracksMutedFrom(int startIndex, bool muted)
    {
        if (_previewTracks == null || _file == null) return;
        for (int i = startIndex; i < _previewTracks.Length && i < _file.Tracks.Count; i++)
        {
            if (_file.Tracks[i].IsConductorTrack) continue;
            _previewTracks[i].Visible = !muted;
        }
        RefreshPreviewVoiceLimits();
    }

    private void ToggleTrackSolo(int index)
    {
        if (_previewTracks == null || (uint)index >= (uint)_previewTracks.Length) return;
        _previewTracks[index].IsSolo = !_previewTracks[index].IsSolo;
        RefreshSoloState();
    }

    /// <summary>Shows the ghost notes of every playable track (the focused track is drawn normally), or hides all.</summary>
    private void SetAllGhostNotes(bool show)
    {
        if (_previewTracks == null || _file == null) return;
        for (int i = 0; i < _previewTracks.Length; i++)
            _previewTracks[i].ShowGhost = show && i < _file.Tracks.Count && !_file.Tracks[i].IsConductorTrack;
    }

    private bool AnyGhostNotesShown()
    {
        if (_previewTracks == null) return false;
        foreach (var t in _previewTracks)
        {
            if (t.ShowGhost) return true;
        }
        return false;
    }

    // ==================== Pitch view (C3-C6 by default) ====================

    private const float DefaultTimePixelsPerSecond = 350f;

    private void RequestPitchFit(EditorPitchViewMode mode)
    {
        _pitchViewMode = mode;
        _pitchFitRequested = true;
    }

    /// <summary>
    /// Applies the fit mode: on request (file open, focus change, Fit buttons) and when the canvas height changes.
    /// A manual vertical zoom or scroll turns the fit off until the next request.
    /// </summary>
    private void UpdatePitchView(float canvasHeight)
    {
        if (_pitchViewMode != EditorPitchViewMode.Free && _pitchFitApplied && !_pitchFitRequested
            && (MathF.Abs(_previewState.CameraTopNote - _pitchFitTop) > 0.01f
                || MathF.Abs(_previewState.NoteMinHeight - _pitchFitNoteHeight) > 0.01f))
        {
            _pitchViewMode = EditorPitchViewMode.Free;
        }

        if (_pitchViewMode == EditorPitchViewMode.Free)
        {
            _pitchFitRequested = false;
            return;
        }

        if (!_pitchFitRequested && MathF.Abs(canvasHeight - _pitchFitHeight) <= 0.5f)
            return;

        var (low, high) = (MidiEditorPitchView.PlayableLow, MidiEditorPitchView.PlayableHigh);
        if (_pitchViewMode == EditorPitchViewMode.FitTrackNotes
            && _file != null && (uint)_selectedTrackIndex < (uint)_file.Tracks.Count
            && GetTrackAnalysis(_file.Tracks[_selectedTrackIndex]) is { LowestNote: { } lo, HighestNote: { } hi })
        {
            (low, high) = (lo, hi);
        }

        var (noteHeight, top) = MidiEditorPitchView.Fit(
            canvasHeight,
            low,
            high,
            MidiEditorPitchView.MinReadableNoteHeight * ImGuiHelpers.GlobalScale,
            40f * ImGuiHelpers.GlobalScale);

        _previewState.NoteMinHeight = noteHeight;
        _previewState.CameraTopNote = top;
        _pitchFitHeight = canvasHeight;
        _pitchFitTop = top;
        _pitchFitNoteHeight = noteHeight;
        _pitchFitApplied = true;
        _pitchFitRequested = false;
    }

    /// <summary>Darkens the rows outside the playable C3-C6 range.</summary>
    private void DrawPlayableBandShade(PianoRenderContext ctx)
    {
        if (!_previewState.ShowC3C6Range)
            return;

        var aboveBottom = ctx.GetNoteTopY(MidiEditorPitchView.PlayableHigh);
        if (aboveBottom > ctx.Y)
        {
            ctx.DrawList.AddRectFilled(
                new Vector2(ctx.X, ctx.Y),
                new Vector2(ctx.X + ctx.Width, MathF.Min(aboveBottom, ctx.Y + ctx.Height)),
                PlayableBandShadeU32);
        }

        var belowTop = ctx.GetNoteBottomY(MidiEditorPitchView.PlayableLow);
        if (belowTop < ctx.Y + ctx.Height)
        {
            ctx.DrawList.AddRectFilled(
                new Vector2(ctx.X, MathF.Max(belowTop, ctx.Y)),
                new Vector2(ctx.X + ctx.Width, ctx.Y + ctx.Height),
                PlayableBandShadeU32);
        }
    }

    // ==================== Notes ====================

    private void DrawGhostNotes(PianoRenderContext ctx, PianoRollWindow pianoRoll)
    {
        if (_previewTracks == null) return;

        for (int i = 0; i < _previewTracks.Length; i++)
        {
            var t = _previewTracks[i];
            if (!t.ShowGhost || i == _selectedTrackIndex) continue;
            var ghostColor = (t.AutoColorU32 & 0x00FFFFFFu) | 0x55000000u;
            pianoRoll.DrawGhostNotes(ctx, t, ghostColor);
        }
    }

    /// <summary>Draws the focused track from the hit list built this frame (live events, drags included).</summary>
    private void DrawFocusedTrackNotes(PianoRenderContext ctx, PianoRollWindow pianoRoll)
    {
        if (_previewTracks == null || (uint)_selectedTrackIndex >= (uint)_previewTracks.Length)
            return;

        var color = _previewTracks[_selectedTrackIndex].AutoColorU32;
        var markRange = _previewState.ShowC3C6Range;
        pianoRoll.PrepareNoteLabels(_previewState);

        foreach (var h in _noteHitList)
        {
            var min = h.RectMin;
            var max = h.RectMax;
            if (max.X - min.X < 2f) max.X = min.X + 2f;
            max.Y -= 2f;

            var outOfRange = markRange
                && (h.DisplayNote < MidiEditorPitchView.PlayableLow || h.DisplayNote > MidiEditorPitchView.PlayableHigh);
            PianoRollWindow.DrawSingleNote(ctx, min, max, h.DisplayNote, color, _previewState,
                outOfRange ? OutOfRangeOutlineU32 : 0u);
        }
    }

    /// <summary>Counts the focused track's notes above and below the visible pitch range (cached).</summary>
    private void RefreshOutOfViewCounts()
    {
        var events = CurrentEvents;
        if (_file == null || events == null)
        {
            _notesAboveView = _notesBelowView = 0;
            return;
        }

        var key = (_file, _file.Version, _selectedTrackIndex, _lastViewStartNote, _lastViewEndNote, events.Count);
        if (key == _outOfViewKey && _editorDragMode == EditorDragMode.None)
            return;
        _outOfViewKey = key;

        var displayState = _previewTracks != null && (uint)_selectedTrackIndex < (uint)_previewTracks.Length
            ? _previewTracks[_selectedTrackIndex]
            : null;
        var transpose = displayState?.UseTrackNameTranspose == true ? displayState.TrackInfo.TransposeFromTrackName : 0;
        var autoAdapt = displayState?.UseAutoAdapt ?? false;

        int above = 0, below = 0;
        foreach (var ev in events)
        {
            if (ev.NoteOffSource == null || ev.Source.Event is not NoteOnEvent noteOn) continue;
            var displayNote = TrackInfo.TranslateNoteNumber((byte)noteOn.NoteNumber, transpose, autoAdapt) + 48;
            if (displayNote > _lastViewEndNote) above++;
            else if (displayNote < _lastViewStartNote) below++;
        }

        _notesAboveView = above;
        _notesBelowView = below;
    }

    private void ScrollToOutOfViewNotes(bool above)
    {
        var events = CurrentEvents;
        if (events == null) return;

        int? target = null;
        foreach (var ev in events)
        {
            if (ev.NoteOffSource == null || ev.Source.Event is not NoteOnEvent noteOn) continue;
            int n = (byte)noteOn.NoteNumber;
            if (above ? n > _lastViewEndNote && (target == null || n < target) : n < _lastViewStartNote && (target == null || n > target))
                target = n;
        }

        if (target == null) return;
        var visible = _lastViewEndNote - _lastViewStartNote;
        _previewState.CameraTopNote = Math.Clamp(target.Value + visible * 0.5f, MathF.Min(visible, 127f), 128f);
        _pitchViewMode = EditorPitchViewMode.Free;
    }

    // ==================== Header, scrollbar, cursor hint ====================

    /// <summary>The focused track, its note facts, the out-of-view jumps, fit and zoom buttons.</summary>
    private void DrawPianoRollHeader()
    {
        if (_file == null) return;

        var scale = ImGuiHelpers.GlobalScale;
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 4f * scale));

        if ((uint)_selectedTrackIndex < (uint)_file.Tracks.Count)
        {
            var track = _file.Tracks[_selectedTrackIndex];
            if (TryResolveTrackInstrumentIcon(track, _selectedTrackIndex, out var iconId, out _))
            {
                DalamudApi.TextureProvider.DrawIcon(iconId, new Vector2(ImGui.GetFrameHeight()));
                ImGui.SameLine();
            }

            var color = _previewTracks != null && (uint)_selectedTrackIndex < (uint)_previewTracks.Length
                ? ImGui.ColorConvertU32ToFloat4(_previewTracks[_selectedTrackIndex].AutoColorU32)
                : Style.Components.Text;
            ImGui.AlignTextToFramePadding();
            using (ImRaii.PushColor(ImGuiCol.Text, color))
                ImGui.TextUnformatted($"{GetCachedTrackDisplayNumber(_selectedTrackIndex)} {track.DisplayName}");

            if (GetTrackAnalysis(track) is { } analysis)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{analysis.NoteCount} notes");
                if (analysis.HasOutOfRangeNotes)
                {
                    ImGui.SameLine();
                    using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Orange))
                        ImGui.TextUnformatted($"{analysis.OutOfRangeAboveCount + analysis.OutOfRangeBelowCount} outside C3-C6");
                    ImUi.ToolTip(MidiEditorOperationHelp.OutOfRangeNotes(analysis.OutOfRangeAboveCount, analysis.OutOfRangeBelowCount));
                }
            }
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("No track");
        }

        // Right side: out-of-view jumps, fit and zoom
        RefreshOutOfViewCounts();
        var sp = ImGui.GetStyle().ItemSpacing.X;
        float rightWidth =
            ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowsAltV) + sp +
            ImUi.GetIconButtonWidth(FontAwesomeIcon.Compress) + sp +
            ImUi.GetIconButtonWidth(FontAwesomeIcon.SearchMinus) + sp +
            ImUi.GetIconButtonWidth(FontAwesomeIcon.SearchPlus) + sp +
            ImUi.GetIconButtonWidth(FontAwesomeIcon.Undo);
        if (_notesAboveView > 0) rightWidth += ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowUp) + sp;
        if (_notesBelowView > 0) rightWidth += ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowDown) + sp;

        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - rightWidth));

        if (_notesAboveView > 0)
        {
            if (ImUi.IconButton(FontAwesomeIcon.ArrowUp, "##notesAbove", MidiEditorOperationHelp.NotesAboveView(_notesAboveView), Style.Colors.Orange))
                ScrollToOutOfViewNotes(above: true);
            ImGui.SameLine();
        }

        if (_notesBelowView > 0)
        {
            if (ImUi.IconButton(FontAwesomeIcon.ArrowDown, "##notesBelow", MidiEditorOperationHelp.NotesBelowView(_notesBelowView), Style.Colors.Orange))
                ScrollToOutOfViewNotes(above: false);
            ImGui.SameLine();
        }

        DrawToggleIconButton(FontAwesomeIcon.ArrowsAltV, "##fitPlayable",
            _pitchViewMode == EditorPitchViewMode.FitPlayableRange, MidiEditorOperationHelp.FitPlayableRange,
            () => RequestPitchFit(EditorPitchViewMode.FitPlayableRange));
        ImGui.SameLine();
        DrawToggleIconButton(FontAwesomeIcon.Compress, "##fitTrackNotes",
            _pitchViewMode == EditorPitchViewMode.FitTrackNotes, MidiEditorOperationHelp.FitTrackNotes,
            () => RequestPitchFit(EditorPitchViewMode.FitTrackNotes));
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.SearchMinus, "##zoomOut", MidiEditorOperationHelp.ZoomOut))
            ZoomTime(1f / 1.25f);
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.SearchPlus, "##zoomIn", MidiEditorOperationHelp.ZoomIn))
            ZoomTime(1.25f);
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Undo, "##zoomReset", MidiEditorOperationHelp.ZoomReset))
            ResetZoom();
    }

    /// <summary>Default time zoom around the view's center, and the C3-C6 fit.</summary>
    private void ResetZoom()
    {
        ZoomTime(DefaultTimePixelsPerSecond / MathF.Max(1f, _previewState.TimePixelsPerSecond));
        RequestPitchFit(EditorPitchViewMode.FitPlayableRange);
    }

    private static void DrawToggleIconButton(FontAwesomeIcon icon, string id, bool active, string tooltip, Action onClick)
    {
        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonBlueNormal, active)
            .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonBlueHovered, active))
        {
            if (ImUi.IconButton(icon, id, tooltip))
                onClick();
        }
    }

    private void ZoomTime(float factor)
    {
        var width = MathF.Max(1f, _pianoRollWidthCache);
        var oldPps = _previewState.TimePixelsPerSecond;
        var center = _previewState.CameraTime + width / oldPps * 0.5;
        var newPps = Math.Clamp(oldPps * factor, 5f, 700f);
        _previewState.TimePixelsPerSecond = newPps;
        SetPreviewCameraTime(center - width / newPps * 0.5);
    }

    private void ZoomPitch(float factor)
    {
        var center = _previewState.CameraTopNote - (_pitchFitHeight > 0 ? _pitchFitHeight : 400f) / MathF.Max(4f, _previewState.NoteMinHeight) * 0.5f;
        _previewState.NoteMinHeight = Math.Clamp(_previewState.NoteMinHeight * factor, 4f, 200f);
        _previewState.CameraTopNote = center + (_pitchFitHeight > 0 ? _pitchFitHeight : 400f) / _previewState.NoteMinHeight * 0.5f;
    }

    /// <summary>Horizontal scrollbar for the song: the thumb is the visible part, drag or click to move.</summary>
    private void DrawTimeScrollbar(Vector2 pos, float width, float height, float pianoRollWidth)
    {
        var dl = ImGui.GetWindowDrawList();
        var visible = pianoRollWidth / MathF.Max(1f, _previewState.TimePixelsPerSecond);
        var total = Math.Max(_previewMaxTime + visible * 0.25, visible);
        var thumbW = MathF.Max(20f * ImGuiHelpers.GlobalScale, (float)(visible / total) * width);
        var travel = MathF.Max(1f, width - thumbW);
        var maxCamera = Math.Max(0.0001, total - visible);
        var thumbX = pos.X + (float)(Math.Clamp(_previewState.CameraTime / maxCamera, 0, 1)) * travel;

        ImGui.SetCursorScreenPos(pos);
        ImGui.InvisibleButton("##timeScrollbar", new Vector2(MathF.Max(1f, width), height));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            var mx = ImGui.GetIO().MousePos.X;
            if (mx < thumbX || mx > thumbX + thumbW)
                SetPreviewCameraTime((mx - pos.X - thumbW * 0.5f) / travel * maxCamera);
        }
        else if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f))
        {
            SetPreviewCameraTime(_previewState.CameraTime + ImGui.GetIO().MouseDelta.X / travel * maxCamera);
        }

        var rounding = height * 0.5f;
        dl.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(ImGuiCol.ScrollbarBg), rounding);
        var thumbColor = active ? ImGuiCol.ScrollbarGrabActive : hovered ? ImGuiCol.ScrollbarGrabHovered : ImGuiCol.ScrollbarGrab;
        dl.AddRectFilled(new Vector2(thumbX, pos.Y), new Vector2(thumbX + thumbW, pos.Y + height), ImGui.GetColorU32(thumbColor), rounding);
    }

    /// <summary>Shows the active tool's icon next to the mouse for the tools that have no system cursor.</summary>
    private void DrawToolCursorHint(PianoRenderContext ctx)
    {
        if (_editorDragMode != EditorDragMode.None) return;
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        if (mouse.X < ctx.CanvasMin.X || mouse.X > ctx.CanvasMax.X || mouse.Y < ctx.CanvasMin.Y || mouse.Y > ctx.CanvasMax.Y)
            return;
        if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows))
            return;

        var tool = io.KeyAlt && _leftTool == EditorMouseTool.Pointer ? EditorMouseTool.Pencil : _leftTool;
        FontAwesomeIcon? icon = tool switch
        {
            EditorMouseTool.Pencil => FontAwesomeIcon.Pen,
            EditorMouseTool.Eraser => FontAwesomeIcon.Eraser,
            _ => null,
        };
        if (icon == null) return;

        var font = UiBuilder.IconFont;
        var size = ImGui.GetFontSize() * 0.9f;
        ImGui.GetForegroundDrawList().AddText(font, size, mouse + new Vector2(10f, -size - 2f), 0xFFFFFFFF, icon.Value.ToIconString());
    }

    // ==================== Frame timings (Debug) ====================

    private void DrawFrameTimingsOverlay(PianoRenderContext ctx)
    {
#if DEBUG
        if (!_showFrameTimings) return;

        var lines = $"top bar   {_frameTimings.GetMilliseconds(EditorFrameSection.TopBar):0.00} ms\n" +
                    $"tracks    {_frameTimings.GetMilliseconds(EditorFrameSection.Tracks):0.00} ms\n" +
                    $"inspector {_frameTimings.GetMilliseconds(EditorFrameSection.Inspector):0.00} ms\n" +
                    $"events    {_frameTimings.GetMilliseconds(EditorFrameSection.EventList):0.00} ms\n" +
                    $"piano     {_frameTimings.GetMilliseconds(EditorFrameSection.PianoRoll):0.00} ms\n" +
                    $"total     {_frameTimings.TotalMilliseconds:0.00} ms";
        var size = ImGui.CalcTextSize(lines);
        var pos = new Vector2(ctx.CanvasMax.X - size.X - 12f, ctx.CanvasMin.Y + 8f);
        ctx.DrawList.AddRectFilled(pos - new Vector2(6f, 4f), pos + size + new Vector2(6f, 4f), 0xC0000000, 4f);
        ctx.DrawList.AddText(pos, 0xFFFFFFFF, lines);
#endif
    }
}
