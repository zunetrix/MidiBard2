using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl;
using MidiBard.Control.MidiControl.Editing;
using MidiBard.Extensions.Time;
using MidiBard.Playlist;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// Track visualization: a read-only piano roll of the loaded song, to check its notes, voice limit and program changes.
/// The drawing is shared with the MIDI editor (<see cref="PianoRollCanvas"/> and the internal methods here).
/// </summary>
internal partial class PianoRollWindow : ThemedWindow
{
    private Configuration Config { get; }
    private TrackVisualizationSettings Settings => Config.TrackVisualization;

    public readonly PianoRollState State = new() { NoteValueGrid = true };

    // Direct bool array for O(1) black-key lookup - faster than HashSet hashing per row
    internal static readonly bool[] IsBlackKey = { false, true, false, true, false, false, true, false, true, false, true, false };

    // Pre-computed RGBA uint constants - avoids repeated ColorConvertFloat4ToU32 of fixed values inside loops
    private static readonly uint BarLineU32 = ToU32(1f, 1f, 1f, 0.25f);
    private static readonly uint SecondLineU32 = ToU32(1f, 1f, 1f, 0.10f);
    private static readonly uint VoiceLimitMarkU32 = ToU32(1f, 0f, 0f, 0.15f);

    // Pre-computed note label strings for all 128 MIDI notes - avoids string allocation per rendered note
    private static readonly string[] NoteLabels = BuildNoteLabels();
    // Text sizes are filled on first render frame (requires active ImGui context)
    private static readonly Vector2[] NoteLabelSizes = new Vector2[128];
    private static bool _noteLabelSizesReady;

    private readonly PianoRollPitchFit _pitchFit = new();
    private float _leftPanelWidth = 290f;
    private float _rollWidth;
    private double _maxTime = 10;
    private double _followedTime = -1;
    private int _hoveredPianoKey = -1;
    private PianoViewport _view;

    private readonly PlaybackSession _session;

    private readonly PlaylistNavigator _navigator;

    public PianoRollWindow(Configuration config, PlaybackSession session, PlaylistNavigator navigator) : base(GetTitle(null))
    {
        Config = config;
        _navigator = navigator;
        _session = session;
        Size = ImGuiHelpers.ScaledVector2(1000, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = ImGuiHelpers.ScaledVector2(500, 250) };
    }

    private static string GetTitle(string? songName)
        => $"{(string.IsNullOrEmpty(songName) ? Language.main_btn_track_visualization : songName)}###PianoRollVisualizerWindow";

    public override void OnOpen()
    {
        base.OnOpen();
        ApplySettings();
        State.AutoFollowPlayback = Settings.FollowPlayback;
    }

    public override void PreDraw()
    {
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (!Config.AllowMovement) Flags |= ImGuiWindowFlags.NoMove;
        if (!Config.AllowResize) Flags |= ImGuiWindowFlags.NoResize;

        WindowName = GetTitle(_session.IsLoaded ? _navigator.CurrentPlayingSong?.GetFileName() : null);
        base.PreDraw();
    }

    public override void Draw()
    {
        RefreshSong();
        if (State.Tracks == null || _session.Current is not { } playback)
        {
            ImGui.TextDisabled("No song loaded.");
            return;
        }

        RefreshAnalysis();
        State.RefreshColorCaches();
        State.TimelinePos = playback.GetCurrentTime<MetricTimeSpan>().GetTotalSeconds();

        var region = ImGui.GetContentRegionAvail();
        // Panel | SameLine | splitter | SameLine | roll area: each SameLine adds ItemSpacing.X
        var splitterWidth = 5f * ImGuiHelpers.GlobalScale + ImGui.GetStyle().ItemSpacing.X * 2f;
        var minPanel = 180f * ImGuiHelpers.GlobalScale;
        var maxPanel = MathF.Max(minPanel, region.X - splitterWidth - minPanel - PianoRollState.PianoKeyWidth);
        _leftPanelWidth = Math.Clamp(_leftPanelWidth, minPanel, maxPanel);

        if (State.ShowLeftPanel)
        {
            using (var panel = ImRaii.Child("##LeftPanel", new Vector2(_leftPanelWidth, region.Y), true, ImGuiWindowFlags.NoScrollbar))
            {
                if (panel) DrawLeftPanel();
            }
            ImGui.SameLine();
            DrawSplitter("##PianoRollSplitter", ref _leftPanelWidth, minPanel, maxPanel);
            ImGui.SameLine();
        }

        using var roll = ImRaii.Child("##PianorollArea", ImGui.GetContentRegionAvail(), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!roll) return;

        DrawHeader();
        DrawRoll();
    }

    private void DrawRoll()
    {
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        var scrollbarHeight = MathF.Round(10f * ImGuiHelpers.GlobalScale);
        var cursor = ImGui.GetCursorScreenPos();
        var available = ImGui.GetContentRegionAvail();
        const float keyWidth = PianoRollState.PianoKeyWidth;
        var width = available.X - keyWidth;
        var height = available.Y - scrollbarHeight - spacing;
        if (width <= 20f || height <= 20f) return;

        _rollWidth = width;
        _pitchFit.Update(State, height, () => _shownNotes.Range);
        FollowPlaybackCursor();

        var min = new Vector2(cursor.X + keyWidth, cursor.Y);
        var ctx = new PianoRenderContext
        {
            DrawList = ImGui.GetWindowDrawList(),
            X = min.X,
            Y = min.Y,
            Width = width,
            Height = height,
            CanvasMin = min,
            CanvasMax = min + new Vector2(width, height),
            View = PianoRollCanvas.BuildViewport(State, width, height),
            PianoKeyWidth = keyWidth,
            PianoKeysX = cursor.X,
        };

        ImGui.SetCursorScreenPos(ctx.CanvasMin);
        ImGui.InvisibleButton("##pianoroll_canvas", new Vector2(width, height),
            ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle);
        HandlePianoInput(ctx);
        var canvasHovered = ImGui.IsItemHovered();

        // the input above moved the camera: draw where it is now
        ctx.View = PianoRollCanvas.BuildViewport(State, width, height);
        _view = ctx.View;

        ctx.DrawList.PushClipRect(ctx.CanvasMin, ctx.CanvasMax, true);
        ctx.DrawList.AddRectFilled(ctx.CanvasMin, ctx.CanvasMax, State.GridDarkColorU32);
        DrawNoteGrid(ctx, State);
        PianoRollCanvas.DrawPlayableBandShade(ctx, State);
        DrawTimeGrid(ctx, _tempoMap, State);
        DrawRangeMarkers(ctx, State);
        DrawNotes(ctx);
        if (State.ShowVoiceLimit) DrawVoiceLimitRegions(ctx, State.VoiceLimitRegions);
        var hoveredChange = State.ShowProgramChangeMarkers ? DrawProgramChangeMarkers(ctx, canvasHovered) : null;
        if (State.ShowTempoMarkers) DrawTempoMarkers(ctx);
        DrawPlaybackCursor(ctx);
        ctx.DrawList.PopClipRect();

        // while the canvas is still the last item: the tooltip checks that it is hovered
        if (hoveredChange is { } change)
            DrawProgramChangeTooltip(change);

        DrawKeys(ctx);

        if (PianoRollCanvas.TimeScrollbar(new Vector2(ctx.X, ctx.CanvasMax.Y + spacing), width, scrollbarHeight, State, _maxTime))
            StopFollowing();
    }

    private void DrawKeys(PianoRenderContext ctx)
    {
        var min = new Vector2(ctx.PianoKeysX, ctx.Y);
        var size = new Vector2(ctx.PianoKeyWidth, ctx.Height);
        // The keys are clipped to the canvas: the top key is partly above the view and must not cover the header.
        ctx.DrawList.PushClipRect(min, min + size, true);
        var hovered = _hoveredPianoKey;
        var keyUnderMouse = DrawPianoKeys(ctx, hovered < 0 ? null : n => n == hovered ? PianoRollCanvas.HoveredKeyColor(n) : null);
        ctx.DrawList.PopClipRect();

        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##piano_keys", size);
        _hoveredPianoKey = ImGui.IsItemHovered() ? keyUnderMouse : -1;
        if (_hoveredPianoKey >= 0)
            ImUi.ToolTip(PianoKeyboard.Label(_hoveredPianoKey));
    }

    // Pure-math equivalent of ImGui.ColorConvertFloat4ToU32 - safe for static field initializers
    private static uint ToU32(float r, float g, float b, float a) =>
        ((uint)(r * 255f + 0.5f)) |
        ((uint)(g * 255f + 0.5f) << 8) |
        ((uint)(b * 255f + 0.5f) << 16) |
        ((uint)(a * 255f + 0.5f) << 24);

    private static string[] BuildNoteLabels()
    {
        var labels = new string[128];
        for (int i = 0; i < 128; i++)
            labels[i] = MidiForgeNotePrimitives.GetMidiNoteName(i);
        return labels;
    }

    // Fill CalcTextSize cache on first render frame - requires active ImGui context
    private void EnsureNoteLabelSizes()
    {
        if (_noteLabelSizesReady) return;
        for (int i = 0; i < 128; i++)
            NoteLabelSizes[i] = ImGui.CalcTextSize(NoteLabels[i]);
        _noteLabelSizesReady = true;
    }

    // Binary search: index of first note with start > maxTime (notes array sorted by start)
    private static int BinarySearchNoteUpper((double start, double end, int note)[] arr, double maxTime)
    {
        int lo = 0, hi = arr.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (arr[mid].start <= maxTime) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    // Binary search: index of first note with start >= minTime (notes array sorted by start)
    // Returns a conservative lower bound that may be slightly before the true first visible note,
    // to account for notes that start before the viewport but extend into it.
    private static int BinarySearchNoteLower((double start, double end, int note)[] arr, double minTime)
    {
        int lo = 0, hi = arr.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (arr[mid].start < minTime) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
