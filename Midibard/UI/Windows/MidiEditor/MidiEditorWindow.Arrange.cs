using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace MidiBard;

/// <summary>
/// Arrange lanes: each track row ends with a thumbnail of the song, so the arrangement can be read at a glance.
/// By default the lanes fit the whole song; zoomed in (ruler buttons, Ctrl + wheel) they show part of it and
/// follow the piano roll, so the part being edited stays in view. Thumbnails are run-length encoded per pixel
/// column and pitch row (<see cref="MidiEditorLaneThumbnail"/>) and cached until the file changes; while the lane
/// width or zoom changes the old thumbnail is stretched and rebuilt once it has been stable for a moment.
/// </summary>
internal partial class MidiEditorWindow
{
    private sealed class LaneCacheEntry
    {
        public int Width;
        public int Rows;
        public int RowCount;
        public LaneThumbnailRun[] Runs = [];
    }

    private const long LaneRebuildDelayMs = 150;
    private const uint LaneViewWindowU32 = 0x18FFFFFF;
    private const uint LaneViewWindowBorderU32 = 0x50FFFFFF;
    private const uint LanePlayheadU32 = 0xFF4DD3FF;

    private readonly Dictionary<EditableTrack, LaneCacheEntry> _laneCache = new();
    private (int Low, int High)? _laneSongPitchRange;   // all tracks' notes; reset with _laneCache
    private int _laneWidthSeen;
    private long _laneWidthChangedAt;

    private const float MaxLaneZoom = 32f;
    private const int MaxLaneThumbnailWidth = 16384;

    private bool _laneCtrlWheelHovered;
    private float _trackListScrollY;
    private float _laneZoom = 1f;      // 1 = the whole song fits the lane
    private double _laneStartSeconds;   // first second shown when zoomed in

    // a short song is not stretched over the whole lane: the lanes always span at least this many seconds
    private const double MinLaneSeconds = 10.0;

    private double LaneTotalSeconds => Math.Max(MinLaneSeconds, _previewMaxTime);
    private double LaneVisibleSeconds => LaneTotalSeconds / _laneZoom;

    private float LaneTimeToX(double seconds, float laneX, float laneWidth)
        => laneX + (float)((seconds - _laneStartSeconds) / LaneVisibleSeconds) * laneWidth;

    /// <summary>Zoomed in, keeps the part of the song the piano roll shows inside the lanes.</summary>
    private void FollowPianoRollInLanes()
    {
        var total = LaneTotalSeconds;
        var laneVisible = LaneVisibleSeconds;
        if (_laneZoom <= 1f)
        {
            _laneStartSeconds = 0;
            return;
        }

        var viewStart = _previewState.CameraTime;
        var viewEnd = viewStart + _pianoRollWidthCache / MathF.Max(1f, _previewState.TimePixelsPerSecond);
        if (viewEnd - viewStart >= laneVisible)
            _laneStartSeconds = viewStart;
        else if (viewStart < _laneStartSeconds)
            _laneStartSeconds = viewStart;
        else if (viewEnd > _laneStartSeconds + laneVisible)
            _laneStartSeconds = viewEnd - laneVisible;

        _laneStartSeconds = Math.Clamp(_laneStartSeconds, 0, Math.Max(0, total - laneVisible));
    }

    private void SetLaneZoom(float zoom)
    {
        _laneZoom = Math.Clamp(zoom, 1f, MaxLaneZoom);
        FollowPianoRollInLanes();
    }

    private void DrawTrackLane(EditableTrack track, int index, TrackDisplayState? displayState, bool isFocused, float rowHeight)
    {
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        if (width < 4f) return;

        TrackLaneWidthChanged(GetLaneThumbnailWidth(width));

        ImGui.InvisibleButton("##lane", new Vector2(width, rowHeight));
        if (ImGui.IsItemHovered())
        {
            if (!ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                ImUi.ToolTip(MidiEditorOperationHelp.TrackLane);
            var io = ImGui.GetIO();
            if (io.KeyCtrl)
            {
                // Ctrl + wheel zooms the lanes; the track list undoes its own scroll (DrawTrackListPanel)
                _laneCtrlWheelHovered = true;
                if (io.MouseWheel != 0f)
                    SetLaneZoom(_laneZoom * (io.MouseWheel > 0 ? 1.25f : 0.8f));
            }
        }
        if (ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (ImGui.IsItemActivated())
                SelectTrack(index);
            NavigatePianoRollToLaneX(ImGui.GetIO().MousePos.X - pos.X, width);
        }
        ImGui.OpenPopupOnItemClick("##TrackContextMenu", ImGuiPopupFlags.MouseButtonRight);

        var dl = ImGui.GetWindowDrawList();
        var max = pos + new Vector2(width, rowHeight);
        dl.PushClipRect(pos, max, true);

        if (isFocused)
            dl.AddRectFilled(pos, max, 0x18FFFFFF);

        if (displayState != null && !track.IsConductorTrack)
        {
            var color = displayState.AutoColorU32;
            if (!displayState.Visible || (_anyTrackSoloed && !displayState.IsSolo))
                color = (color & 0x00FFFFFFu) | 0x50000000u;
            DrawLaneThumbnail(dl, track, displayState, pos, width, rowHeight, color);
        }

        // the part of the song the piano roll shows, and the playhead
        var visible = _pianoRollWidthCache / MathF.Max(1f, _previewState.TimePixelsPerSecond);
        var vx0 = LaneTimeToX(_previewState.CameraTime, pos.X, width);
        var vx1 = LaneTimeToX(_previewState.CameraTime + visible, pos.X, width);
        dl.AddRectFilled(new Vector2(vx0, pos.Y), new Vector2(vx1, max.Y), LaneViewWindowU32);
        if (isFocused)
            dl.AddRect(new Vector2(vx0, pos.Y), new Vector2(vx1, max.Y), LaneViewWindowBorderU32);

        if (_playbackPreview.DurationSeconds > 0)
        {
            var px = LaneTimeToX(_playbackPreview.PositionSeconds, pos.X, width);
            dl.AddLine(new Vector2(px, pos.Y), new Vector2(px, max.Y), LanePlayheadU32, 1f);
        }

        dl.PopClipRect();
    }

    /// <summary>The thumbnail covers the whole song: the lane width times the zoom (capped).</summary>
    private int GetLaneThumbnailWidth(float laneWidth)
        => (int)MathF.Min(laneWidth * _laneZoom, MaxLaneThumbnailWidth);

    private void TrackLaneWidthChanged(int width)
    {
        if (width == _laneWidthSeen) return;
        _laneWidthSeen = width;
        _laneWidthChangedAt = Stopwatch.GetTimestamp();
    }

    private bool LaneWidthIsSettled()
        => (Stopwatch.GetTimestamp() - _laneWidthChangedAt) * 1000 / Stopwatch.Frequency >= LaneRebuildDelayMs;

    private void DrawLaneThumbnail(
        ImDrawListPtr dl,
        EditableTrack track,
        TrackDisplayState displayState,
        Vector2 pos,
        float width,
        float height,
        uint color)
    {
        var padding = 2f * ImGuiHelpers.GlobalScale;
        var usable = height - padding * 2f;
        // one pitch row per pixel: every lane maps the song's whole pitch range onto its height, so the same note
        // sits at the same height in every lane (a bass drum on G3 draws below a snare on E4)
        var rows = Math.Max(4, (int)(usable / ImGuiHelpers.GlobalScale));
        var w = GetLaneThumbnailWidth(width);
        var (songLow, songHigh) = _laneSongPitchRange ??= ComputeLaneSongPitchRange();

        if (!_laneCache.TryGetValue(track, out var entry)
            || entry.Rows != rows
            || (entry.Width != w && LaneWidthIsSettled()))
        {
            entry ??= new LaneCacheEntry();
            entry.Width = w;
            entry.Rows = rows;
            entry.Runs = MidiEditorLaneThumbnail.Build(displayState.Notes, w, rows, LaneTotalSeconds, songLow, songHigh);
            entry.RowCount = MidiEditorLaneThumbnail.GetRowCount(rows, songLow, songHigh);
            _laneCache[track] = entry;
        }

        if (entry.Runs.Length == 0) return;

        var rowH = usable / Math.Max(1, entry.RowCount);
        // a note is at least this tall, so a wide song range does not shrink notes to hairlines
        var noteH = MathF.Max(rowH - 0.5f, 2f * ImGuiHelpers.GlobalScale);
        var top = pos.Y + padding;
        var bottom = top + usable;
        // thumbnail pixels -> lane pixels, shifted to the first second shown
        var songWidth = width * _laneZoom;
        var scaleX = songWidth / MathF.Max(1f, entry.Width);
        var offsetX = pos.X - (float)(_laneStartSeconds / LaneTotalSeconds) * songWidth;
        var right = pos.X + width;

        foreach (var run in entry.Runs)
        {
            var x0 = offsetX + run.X0 * scaleX;
            var x1 = offsetX + run.X1 * scaleX;
            if (x1 < pos.X || x0 > right) continue;
            var y0 = MathF.Min(top + run.Row * rowH, bottom - noteH);
            dl.AddRectFilled(new Vector2(x0, y0), new Vector2(MathF.Max(x1, x0 + 1f), y0 + noteH), color);
        }
    }

    private (int Low, int High) ComputeLaneSongPitchRange()
    {
        var low = int.MaxValue;
        var high = int.MinValue;
        if (_previewTracks != null)
        {
            foreach (var state in _previewTracks)
            {
                foreach (var n in state.Notes)
                {
                    if (n.noteNumber < low) low = n.noteNumber;
                    if (n.noteNumber > high) high = n.noteNumber;
                }
            }
        }

        return low > high ? (0, 0) : (low, high);
    }

    private void NavigatePianoRollToLaneX(float x, float laneWidth)
    {
        var time = _laneStartSeconds + Math.Clamp(x / MathF.Max(1f, laneWidth), 0f, 1f) * LaneVisibleSeconds;
        var visible = _pianoRollWidthCache / MathF.Max(1f, _previewState.TimePixelsPerSecond);
        SetPreviewCameraTime(time - visible * 0.5);
    }

    /// <summary>
    /// Time labels over the lanes, spaced so they never overlap, and the lane zoom buttons on the right.
    /// Also where the lanes follow the piano roll, once per frame.
    /// </summary>
    private void DrawLaneRuler()
    {
        FollowPianoRollInLanes();

        var pos = ImGui.GetCursorScreenPos();
        var fullWidth = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        var sp = ImGui.GetStyle().ItemSpacing.X;
        var buttonsWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowsAltV) + ImUi.GetIconButtonWidth(FontAwesomeIcon.SearchMinus) + ImUi.GetIconButtonWidth(FontAwesomeIcon.SearchPlus)
                           + ImUi.GetIconButtonWidth(FontAwesomeIcon.ArrowsAltH) + sp * 4f;
        var width = fullWidth - buttonsWidth;

        if (width >= 20f)
            DrawLaneRulerLabels(pos, width, height);

        ImGui.SetCursorScreenPos(new Vector2(pos.X + MathF.Max(0f, width) + sp, pos.Y));
        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonBlueNormal, _trackLaneHeight > 0f))
        {
            if (ImUi.IconButton(FontAwesomeIcon.ArrowsAltV, "##laneHeight", MidiEditorOperationHelp.LaneHeight))
                ImGui.OpenPopup("##laneHeightPopup");
        }
        using (var popup = ImRaii.Popup("##laneHeightPopup"))
        {
            if (popup)
            {
                ImGui.TextDisabled("Lane height");
                foreach (var (label, laneHeight) in TrackLaneHeights)
                {
                    if (ImGui.Selectable(label, _trackLaneHeight == laneHeight))
                        SetTrackLaneHeight(laneHeight);
                }
            }
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(_laneZoom <= 1f))
        {
            if (ImUi.IconButton(FontAwesomeIcon.SearchMinus, "##laneZoomOut", MidiEditorOperationHelp.LaneZoomOut))
                SetLaneZoom(_laneZoom * 0.5f);
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(_laneZoom >= MaxLaneZoom))
        {
            if (ImUi.IconButton(FontAwesomeIcon.SearchPlus, "##laneZoomIn", MidiEditorOperationHelp.LaneZoomIn))
                SetLaneZoom(_laneZoom * 2f);
        }
        ImGui.SameLine();
        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonBlueNormal, _laneZoom <= 1f))
        {
            if (ImUi.IconButton(FontAwesomeIcon.ArrowsAltH, "##laneFitSong", MidiEditorOperationHelp.LaneFitSong))
                SetLaneZoom(1f);
        }
    }

    private void DrawLaneRulerLabels(Vector2 pos, float width, float height)
    {
        var visibleSeconds = LaneVisibleSeconds;
        var minSpacing = 60f * ImGuiHelpers.GlobalScale;
        double[] steps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600];
        var step = steps[^1];
        foreach (var s in steps)
        {
            if (s / visibleSeconds * width >= minSpacing)
            {
                step = s;
                break;
            }
        }

        var dl = ImGui.GetWindowDrawList();
        var textColor = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        dl.PushClipRect(pos, pos + new Vector2(width, height), true);
        var first = Math.Floor(_laneStartSeconds / step) * step;
        var end = Math.Min(LaneTotalSeconds, _laneStartSeconds + visibleSeconds);
        for (var t = first; t <= end; t += step)
        {
            var x = LaneTimeToX(t, pos.X, width);
            dl.AddLine(new Vector2(x, pos.Y + height * 0.6f), new Vector2(x, pos.Y + height), textColor);
            var label = $"{(int)t / 60}:{(int)t % 60:00}";
            dl.AddText(new Vector2(x + 3f, pos.Y + 2f), textColor, label);
        }
        dl.PopClipRect();
    }
}
