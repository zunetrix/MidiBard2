using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control.MidiControl.Editing.Commands;
using MidiBard.Control.MidiControl.Editing.Commands.Preview;
using MidiBard.Extensions.Time;

namespace MidiBard;

internal partial class MidiEditorWindow
{
    private double _previewMaxTime = 10.0;

    private void DrawPianoRollPanel()
    {
        using var child = ImRaii.Child("##PianoRollChild", Vector2.Zero, false, ImGuiWindowFlags.NoScrollbar);
        if (!child) return;

        _previewState.RefreshColorCaches();
        _playbackPreview.Update();

        if (_previewTracks == null)
        {
            ImGui.TextDisabled("No file loaded.");
            return;
        }

        using var timing = _frameTimings.Measure(EditorFrameSection.PianoRoll);

        var contentRegion = ImGui.GetContentRegionAvail();
        const float splitterWidth = 5f;
        float minPanelPx = 100f * ImGuiHelpers.GlobalScale;
        float pianoKeyWidth = PianoRollState.PianoKeyWidth;
        float maxPanelPx = MathF.Max(minPanelPx, contentRegion.X - minPanelPx - pianoKeyWidth);
        _previewLeftPanelWidth = MathF.Max(minPanelPx, MathF.Min(_previewLeftPanelWidth, maxPanelPx));

        float trackPanelWidth = _previewState.ShowLeftPanel ? _previewLeftPanelWidth : 0f;
        float effectiveSplitter = _previewState.ShowLeftPanel ? splitterWidth : 0f;
        float rollAreaWidth = contentRegion.X - trackPanelWidth - effectiveSplitter;
        float pianoRollWidth = rollAreaWidth - pianoKeyWidth;

        var pianoRoll = Windows.Get<PianoRollWindow>();

        if (_previewState.ShowLeftPanel)
        {
            ImGui.BeginChild("##PreviewLeftPanel", new Vector2(_previewLeftPanelWidth, contentRegion.Y), true, ImGuiWindowFlags.NoScrollbar);

            ImGui.BeginChild("##PreviewVoiceLimitArea", new Vector2(0, -1), false);
            DrawPreviewVoiceLimitList(pianoRollWidth);
            ImGui.EndChild();

            ImGui.EndChild();
            ImGui.SameLine();
            pianoRoll.DrawSplitter("##PreviewSplitter", ref _previewLeftPanelWidth, minPanelPx, maxPanelPx);
            ImGui.SameLine();
        }

        if (pianoRollWidth <= 0 || contentRegion.Y <= 0) return;
        _pianoRollWidthCache = pianoRollWidth;

        ImGui.BeginChild("##PreviewRollArea", new Vector2(rollAreaWidth, contentRegion.Y), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        DrawPianoRollHeader();

        var style = ImGui.GetStyle();
        var scrollbarHeight = MathF.Round(10f * ImGuiHelpers.GlobalScale);
        float pianoRollHeight = ImGui.GetContentRegionAvail().Y - scrollbarHeight - style.ItemSpacing.Y;
        if (pianoRollHeight <= 20f)
        {
            ImGui.EndChild();
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var cursor = ImGui.GetCursorScreenPos();

        UpdatePitchView(pianoRollHeight);
        FollowPlaybackPreview(pianoRollWidth);
        var view = BuildPreviewViewport(pianoRollWidth, pianoRollHeight);
        _lastViewStartNote = view.StartNote;
        _lastViewEndNote = view.EndNote;
        var ctx = new PianoRenderContext
        {
            DrawList = drawList,
            X = cursor.X + pianoKeyWidth,
            Y = cursor.Y,
            Width = pianoRollWidth,
            Height = pianoRollHeight,
            CanvasMin = new Vector2(cursor.X + pianoKeyWidth, cursor.Y),
            CanvasMax = new Vector2(cursor.X + pianoKeyWidth + pianoRollWidth, cursor.Y + pianoRollHeight),
            View = view,
            PianoKeyWidth = pianoKeyWidth,
            PianoKeysX = cursor.X,
        };

        // InvisibleButton must come before HandleEditorInteraction so IsItemActive/IsItemHovered refer to it.
        // The hit list is also what the focused track is drawn from, so it is built every frame.
        ImGui.SetCursorScreenPos(ctx.CanvasMin);
        ImGui.InvisibleButton("##preview_roll", new Vector2(pianoRollWidth, pianoRollHeight),
            ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
        BuildNoteHitList(ctx);
        HandleEditorInteraction(ctx);

        // Context menu on right-click when the right tool is "Context menu". Two paths:
        // 1. Deferred open: when a right-click was captured while a popup was already
        //    open (ImGui consumed the click to close it), reopen at the new position.
        // 2. Normal open: first right-click on the InvisibleButton.
        var contextMenuState = GetPianoRollContextMenuState();
        if (contextMenuState.Requested)
        {
            contextMenuState.Requested = false;
            ImGui.SetNextWindowPos(contextMenuState.MousePos, ImGuiCond.Appearing);
            ImGui.OpenPopup("##PianoRollContextMenu");
        }
        else if (IsRightToolContextMenu())
        {
            ImGui.OpenPopupOnItemClick("##PianoRollContextMenu", ImGuiPopupFlags.MouseButtonRight);
        }
        DrawPianoRollContextMenu();

        drawList.AddRectFilled(ctx.CanvasMin, ctx.CanvasMax, _previewState.GridDarkColorU32);
        drawList.PushClipRect(ctx.CanvasMin, ctx.CanvasMax, true);
        pianoRoll.DrawNoteGrid(ctx, _previewState);
        DrawPlayableBandShade(ctx);
        pianoRoll.DrawTimeGrid(ctx, _previewTempoMap, _previewState);
        pianoRoll.DrawRangeMarkers(ctx, _previewState);
        DrawGhostNotes(ctx, pianoRoll);
        DrawFocusedTrackNotes(ctx, pianoRoll);
        DrawEditorOverlay(ctx);
        if (_previewState.ShowProgramChangeMarkers) DrawProgramChangeMarkers(ctx);
        if (_previewState.ShowTempoMarkers) DrawTempoMarkers(ctx);
        if (_previewState.ShowTimeSignatureMarkers) DrawTimeSignatureMarkers(ctx);
        pianoRoll.DrawVoiceLimitRegions(ctx, _previewState.VoiceLimitRegions);
        DrawFrameTimingsOverlay(ctx);
        drawList.PopClipRect();

        // The keys are clipped to the canvas: the top key is partly above the view and must not cover the header.
        var keysMin = new Vector2(cursor.X, cursor.Y);
        var keysMax = new Vector2(cursor.X + pianoKeyWidth, cursor.Y + pianoRollHeight);
        drawList.PushClipRect(keysMin, keysMax, true);
        pianoRoll.DrawPianoKeys(ctx);
        drawList.PopClipRect();

        // Piano key hover + click-to-play
        ImGui.SetCursorScreenPos(new Vector2(cursor.X, cursor.Y));
        ImGui.InvisibleButton("##piano_key_click", new Vector2(pianoKeyWidth, pianoRollHeight),
            ImGuiButtonFlags.MouseButtonLeft);

        if (_previewState.ShowNotePreview)
        {
            if (ImGui.IsItemHovered())
            {
                var mousePos = ImGui.GetMousePos();
                var note = ctx.ScreenYToNote(mousePos.Y);
                if (note >= 0 && note < 128)
                {
                    var isBlack = PianoRollWindow.IsBlackKey[note % 12];
                    var overlayColor = isBlack ? 0x60FFFFFFu : 0x304296F9u;
                    var top = ctx.GetNoteTopY(note);
                    var bottom = top + ctx.View.NoteHeight;
                    drawList.AddRectFilled(
                        new Vector2(cursor.X, MathF.Max(top, keysMin.Y)),
                        new Vector2(cursor.X + pianoKeyWidth, MathF.Min(bottom, keysMax.Y)),
                        overlayColor);
                }
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                var mousePos = ImGui.GetMousePos();
                var note = ctx.ScreenYToNote(mousePos.Y);
                if (note >= 0 && note < 128)
                {
                    var instrumentId = _selectedTrackIndex >= 0
                        ? _playbackPreview.GetTrackInstrumentId(_selectedTrackIndex)
                        : 2u;
                    _playbackPreview.AuditionNote(note, 0, instrumentId, 700);
                }
            }
        }

        DrawTimeScrollbar(
            new Vector2(ctx.CanvasMin.X, ctx.CanvasMax.Y + style.ItemSpacing.Y),
            pianoRollWidth,
            scrollbarHeight,
            pianoRollWidth);

        DrawToolCursorHint(ctx);
        HandleEditorKeyboard();
        ImGui.EndChild();
    }

    private void DrawPlaybackPreviewControls()
    {
        using (ImRaii.Disabled(!_playbackPreview.HasEvents))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Backward, "##previewRestartPlayback", MidiEditorPreviewControlTooltips.RestartPreview,
                    size: Style.Dimensions.ButtonLarge))
            {
                ExecutePreviewTransportCommand(new RestartPreviewCommand(), new EditorOperationEmptyOptions());
                EnsurePlaybackPreviewVisible(_pianoRollWidthCache);
            }

            ImGui.SameLine();

            var playPauseIcon = _playbackPreview.IsPlaying ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play;
            var playPauseTooltip = _playbackPreview.IsPlaying
                ? MidiEditorPreviewControlTooltips.PausePreview
                : MidiEditorPreviewControlTooltips.ResumePreview;
            if (ImUi.IconButton(playPauseIcon, "##previewPlayPause", playPauseTooltip,
                    size: Style.Dimensions.ButtonLarge))
            {
                if (_playbackPreview.IsPlaying)
                {
                    ExecutePreviewTransportCommand(new PausePreviewCommand(), new EditorOperationEmptyOptions());
                }
                else
                {
                    ExecutePreviewTransportCommand(new ResumePreviewCommand(), new EditorOperationEmptyOptions());
                    EnsurePlaybackPreviewVisible(_pianoRollWidthCache);
                }
            }

            ImGui.SameLine();

            if (ImUi.IconButton(FontAwesomeIcon.Stop, "##previewStopPlayback", MidiEditorPreviewControlTooltips.StopPreview,
                    size: Style.Dimensions.ButtonLarge))
            {
                ExecutePreviewTransportCommand(new StopPreviewCommand(), new EditorOperationEmptyOptions());
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(145 * ImGuiHelpers.GlobalScale);
            var position = (float)_playbackPreview.PositionSeconds;
            var duration = Math.Max(0.0, _playbackPreview.DurationSeconds);
            if (ImGui.SliderFloat("##previewPlaybackPosition", ref position, 0f, (float)Math.Max(duration, 0.001),
                    $"{_playbackPreview.PositionSeconds.FormatSecondsToTime()} / {duration.FormatSecondsToTime()}"))
            {
                ExecutePreviewTransportCommand(new SeekPreviewCommand(), new SeekPreviewOptions(position));
                EnsurePlaybackPreviewVisible(_pianoRollWidthCache);
            }
        }

    }

    private PreviewCommandExecutionResult<PreviewTransportResult> ExecutePreviewTransportCommand<TOptions>(
        IPreviewCommand<TOptions, PreviewTransportResult> command,
        TOptions options)
        => _previewCommandExecutor.Execute(command, CreatePreviewCommandContext(), options);

    private void StopPlaybackPreview()
        => ExecutePreviewTransportCommand(new StopPreviewCommand(), new EditorOperationEmptyOptions());

    private void DrawPreviewVoiceLimitList(float pianoRollWidth)
    {
        if (_previewTracks == null) return;

        var regions = _previewState.VoiceLimitRegions;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"Voice Limit ({regions.Count})");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80 * ImGuiHelpers.GlobalScale);
        int maxVoices = _previewState.MaxVoiceLimit;
        if (ImGui.InputInt("Max##PreviewMaxVoice", ref maxVoices, 1, 1))
        {
            _previewState.MaxVoiceLimit = Math.Clamp(maxVoices, 1, 30);
            RefreshPreviewVoiceLimits();
        }
        ImGui.Separator();

        using var list = ImRaii.Child("##PreviewVoiceLimitList");
        if (!list) return;

        for (int i = 0; i < regions.Count; i++)
        {
            var r = regions[i];
            bool selected = _previewState.SelectedVoiceLimitItem == i;
            using (ImRaii.PushColor(ImGuiCol.Header, Style.Components.ButtonBlueHovered, selected)
                .Push(ImGuiCol.HeaderHovered, Style.Components.ButtonBlueHovered, selected)
                .Push(ImGuiCol.HeaderActive, Style.Components.ButtonBlueHovered, selected))
            {
                string label = $"{i + 1:000} - {r.start.GetDurationString()} ({r.noteCount})##prevVL_{i}";
                if (ImGui.Selectable(label, selected))
                {
                    _previewState.SelectedVoiceLimitItem = i;
                    CenterPreviewViewOnTime(r.start, pianoRollWidth);
                }
            }
        }
    }

    private void RefreshPreviewVoiceLimits()
    {
        if (_previewTracks == null)
        {
            _previewState.VoiceLimitRegions = new List<(double, double, int)>();
            return;
        }
        _previewState.VoiceLimitRegions = PianoRollWindow.ComputeVoiceLimitRegions(
            _previewTracks, _previewState.MaxVoiceLimit, _previewState.GroupVoiceLimitRegions);
    }

    private void CenterPreviewViewOnTime(double time, float pianoRollWidth)
    {
        float visibleTime = pianoRollWidth / _previewState.TimePixelsPerSecond;
        _previewState.CameraTime = time - visibleTime * 0.3;
        _previewState.CameraTime = Math.Max(0, Math.Min(_previewState.CameraTime, _previewMaxTime));
    }

    private void FollowPlaybackPreview(float pianoRollWidth)
    {
        if (!_playbackPreview.IsPlaying)
            return;

        var visibleTime = GetPreviewVisibleTime(pianoRollWidth);
        _previewState.CameraTime = MidiEditorPreviewCamera.FollowPlayback(
            _previewState.CameraTime,
            _playbackPreview.PositionSeconds,
            visibleTime,
            _previewMaxTime);
    }

    private void EnsurePlaybackPreviewVisible(float pianoRollWidth)
    {
        var visibleTime = GetPreviewVisibleTime(pianoRollWidth);
        _previewState.CameraTime = MidiEditorPreviewCamera.EnsureVisible(
            _previewState.CameraTime,
            _playbackPreview.PositionSeconds,
            visibleTime,
            _previewMaxTime);
    }

    private double GetPreviewVisibleTime(float pianoRollWidth)
        => MidiEditorPreviewCamera.GetVisibleTime(pianoRollWidth, _previewState.TimePixelsPerSecond);

    private void SetPreviewCameraTime(double cameraTime)
        => _previewState.CameraTime = MidiEditorPreviewCamera.Clamp(cameraTime, _previewMaxTime);

    private static TrackDisplayState[] CreatePreviewTrackDisplayStates(PreviewSnapshot snapshot)
    {
        var tracks = snapshot.Tracks
            .Select(track => new TrackDisplayState
            {
                TrackInfo = new TrackInfo { Index = track.TrackIndex, TrackName = string.Empty },
                Notes = track.Notes
                    .Select(note => (note.StartSeconds, note.EndSeconds, note.NoteNumber))
                    .ToArray(),
                Visible = !track.IsConductorTrack,
                UseTrackNameTranspose = false,
                UseAutoAdapt = false,
            })
            .ToArray();

        RefreshTrackAutoColors(tracks);
        return tracks;
    }

    private void ApplyPersistedTrackViewSettings()
    {
        if (_previewTracks == null) return;
        var settings = Config.MidiEditor;
        foreach (var t in _previewTracks)
        {
            t.UseTrackNameTranspose = settings.UseTrackNameTranspose;
            t.UseAutoAdapt = settings.UseAutoAdapt;
        }
    }

    private static void ApplyPreviewTrackNames(TrackDisplayState[] previewTracks, IReadOnlyList<EditableTrack> tracks)
    {
        for (int i = 0; i < previewTracks.Length && i < tracks.Count; i++)
        {
            previewTracks[i].TrackInfo = new TrackInfo
            {
                Index = i,
                TrackName = tracks[i].Name,
            };
        }
    }

    private static void RefreshTrackAutoColors(TrackDisplayState[] tracks)
    {
        int count = tracks.Length;
        for (int i = 0; i < count; i++)
        {
            var t = tracks[i];
            var color = t.Color ?? PianoRollWindow.GetTrackColor(t.TrackInfo.Index, count);
            t.AutoColorU32 = ImGui.ColorConvertFloat4ToU32(color);
        }
    }

    private PianoViewport BuildPreviewViewport(float width, float height)
    {
        float noteHeight = Math.Max(_previewState.NoteMinHeight, 4f);
        float pps = _previewState.TimePixelsPerSecond;
        float visibleNotes = height / noteHeight;

        return new PianoViewport
        {
            NoteHeight = noteHeight,
            PixelsPerSecond = pps,
            VisibleNotes = visibleNotes,
            TopNote = _previewState.CameraTopNote,
            StartNote = (int)Math.Floor(_previewState.CameraTopNote - visibleNotes),
            EndNote = (int)Math.Ceiling(_previewState.CameraTopNote),
            StartTime = _previewState.CameraTime,
            EndTime = _previewState.CameraTime + (width / pps),
        };
    }

}
