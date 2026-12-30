using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace MidiBard;

internal enum PianoRollPitchMode
{
    FitPlayableRange,
    FitTrackNotes,
    Free,
}

/// <summary>
/// Keeps the pitch view fitted to C3-C6 or to the notes: on request and when the canvas height changes. A manual vertical
/// zoom or scroll turns the fit off until the next request.
/// </summary>
internal sealed class PianoRollPitchFit
{
    private bool _requested = true;
    private bool _applied;
    private float _height;
    private float _top;
    private float _noteHeight;

    public PianoRollPitchMode Mode { get; private set; } = PianoRollPitchMode.FitPlayableRange;

    public void Request(PianoRollPitchMode mode)
    {
        Mode = mode;
        _requested = true;
    }

    /// <summary>Leaves the pitch where it is.</summary>
    public void Release() => Mode = PianoRollPitchMode.Free;

    /// <param name="noteRange">Lowest and highest note for <see cref="PianoRollPitchMode.FitTrackNotes"/>; null = C3-C6.</param>
    public void Update(PianoRollState state, float canvasHeight, Func<(int Low, int High)?> noteRange)
    {
        if (Mode != PianoRollPitchMode.Free && _applied && !_requested
            && (MathF.Abs(state.CameraTopNote - _top) > 0.01f || MathF.Abs(state.NoteMinHeight - _noteHeight) > 0.01f))
        {
            Mode = PianoRollPitchMode.Free;
        }

        if (Mode == PianoRollPitchMode.Free)
        {
            _requested = false;
            return;
        }

        if (!_requested && MathF.Abs(canvasHeight - _height) <= 0.5f)
            return;

        var (low, high) = (Mode == PianoRollPitchMode.FitTrackNotes ? noteRange() : null)
                          ?? (MidiEditorPitchView.PlayableLow, MidiEditorPitchView.PlayableHigh);
        (_noteHeight, _top) = MidiEditorPitchView.Fit(
            canvasHeight,
            low,
            high,
            MidiEditorPitchView.MinReadableNoteHeight * ImGuiHelpers.GlobalScale,
            40f * ImGuiHelpers.GlobalScale);

        state.NoteMinHeight = _noteHeight;
        state.CameraTopNote = _top;
        _height = canvasHeight;
        _applied = true;
        _requested = false;
    }
}

/// <summary>
/// What the piano rolls of the MIDI editor and of the track visualization have in common: camera, zoom, wheel, scrollbar,
/// markers.
/// </summary>
internal static class PianoRollCanvas
{
    public const float DefaultPixelsPerSecond = 350f;
    public const float MinPixelsPerSecond = 5f;
    public const float MaxPixelsPerSecond = 700f;
    public const float MinNoteHeight = 4f;
    public const float MaxNoteHeight = 200f;

    public const uint OutOfRangeOutlineU32 = 0xFF4040FF;
    public const uint TempoMarkerColor = 0xFFE0A030;
    public const uint TimeSigMarkerColor = 0xFF30A0E0;
    private const uint PlayableBandShadeU32 = 0x66000000;

    public static readonly (BeatSubdivision Division, string Label)[] GridOptions =
    [
        (BeatSubdivision.Bars, "Bar"),
        (BeatSubdivision.Beat, "Beat"),
        (BeatSubdivision.Half, "1/2 note"),
        (BeatSubdivision.Quarter, "1/4 note"),
        (BeatSubdivision.Eighth, "1/8 note"),
        (BeatSubdivision.Sixteenth, "1/16 note"),
        (BeatSubdivision.ThirtySecond, "1/32 note"),
        (BeatSubdivision.SixtyFourth, "1/64 note"),
        (BeatSubdivision.OneTwentyEighth, "1/128 note"),
    ];

    public static bool IsPlayable(int note) => note is >= MidiEditorPitchView.PlayableLow and <= MidiEditorPitchView.PlayableHigh;

    // ==================== Camera ====================

    public static PianoViewport BuildViewport(PianoRollState state, float width, float height)
    {
        var noteHeight = Math.Max(state.NoteMinHeight, MinNoteHeight);
        var visibleNotes = height / noteHeight;
        return new PianoViewport
        {
            NoteHeight = noteHeight,
            PixelsPerSecond = state.TimePixelsPerSecond,
            VisibleNotes = visibleNotes,
            TopNote = state.CameraTopNote,
            StartNote = (int)Math.Floor(state.CameraTopNote - visibleNotes),
            EndNote = (int)Math.Ceiling(state.CameraTopNote),
            StartTime = state.CameraTime,
            EndTime = state.CameraTime + width / state.TimePixelsPerSecond,
        };
    }

    public static void SetCameraTime(PianoRollState state, double time, double maxTime)
        => state.CameraTime = MidiEditorPreviewCamera.Clamp(time, maxTime);

    public static void ClampCamera(PianoRenderContext ctx, PianoRollState state, double maxTime)
    {
        var visibleNotes = ctx.Height / ctx.View.NoteHeight;
        state.CameraTopNote = Math.Clamp(state.CameraTopNote, Math.Min(visibleNotes, 127f), 127f);
        SetCameraTime(state, state.CameraTime, maxTime);
    }

    /// <summary>Moves the view with the mouse drag of this frame.</summary>
    public static void Pan(PianoRenderContext ctx, PianoRollState state, Vector2 mouseDelta, double maxTime)
    {
        state.CameraTime -= mouseDelta.X / ctx.View.PixelsPerSecond;
        state.CameraTopNote += (state.InvertVerticalDrag ? 1 : -1) * mouseDelta.Y / ctx.View.NoteHeight;
        ClampCamera(ctx, state, maxTime);
    }

    /// <summary>
    /// Wheel scrolls the pitch, Shift+wheel scrolls the time, Ctrl+wheel zooms the time and Alt+wheel zooms the
    /// pitch, around the mouse.
    /// </summary>
    public static void HandleWheel(PianoRenderContext ctx, PianoRollState state, ImGuiIOPtr io, double maxTime)
    {
        var wheel = io.MouseWheel;
        var mouse = io.MousePos;

        if (io.KeyCtrl)
        {
            var mouseTime = ctx.ScreenXToTime(mouse.X);
            var newPps = Math.Clamp(state.TimePixelsPerSecond * MathF.Pow(1.15f, wheel), MinPixelsPerSecond, MaxPixelsPerSecond);
            state.TimePixelsPerSecond = newPps;
            SetCameraTime(state, mouseTime - (mouse.X - ctx.X) / newPps, maxTime);
        }
        else if (io.KeyAlt)
        {
            var mouseNote = ctx.View.TopNote - (mouse.Y - ctx.Y) / ctx.View.NoteHeight;
            var newHeight = Math.Clamp(state.NoteMinHeight * MathF.Pow(1.1f, wheel), MinNoteHeight, MaxNoteHeight);
            state.NoteMinHeight = newHeight;
            state.CameraTopNote = mouseNote + (mouse.Y - ctx.Y) / newHeight;
            ClampCamera(ctx, state, maxTime);
        }
        else if (io.KeyShift)
        {
            SetCameraTime(state, state.CameraTime - wheel * ctx.Width / ctx.View.PixelsPerSecond * 0.1, maxTime);
        }
        else
        {
            state.CameraTopNote += wheel * 3f;
            ClampCamera(ctx, state, maxTime);
        }
    }

    /// <summary>Zooms the time around the middle of the view.</summary>
    public static void ZoomTime(PianoRollState state, float factor, float width, double maxTime)
    {
        width = MathF.Max(1f, width);
        var center = state.CameraTime + width / state.TimePixelsPerSecond * 0.5;
        var newPps = Math.Clamp(state.TimePixelsPerSecond * factor, MinPixelsPerSecond, MaxPixelsPerSecond);
        state.TimePixelsPerSecond = newPps;
        SetCameraTime(state, center - width / newPps * 0.5, maxTime);
    }

    // ==================== Controls ====================

    public static void ToggleIconButton(FontAwesomeIcon icon, string id, bool active, string tooltip, Action onClick)
    {
        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonBlueNormal, active)
            .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonBlueHovered, active))
        {
            if (ImUi.IconButton(icon, id, tooltip))
                onClick();
        }
    }

    /// <returns>True when another grid was picked.</returns>
    public static bool GridCombo(PianoRollState state, string tooltip)
    {
        var changed = false;
        var current = Array.FindIndex(GridOptions, o => o.Division == state.BeatDivision);
        ImGui.SetNextItemWidth(ImGui.CalcTextSize("1/128 note").X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2f);
        using (var combo = ImRaii.Combo("##gridDivision", current >= 0 ? GridOptions[current].Label : "?"))
        {
            if (combo)
            {
                foreach (var (division, label) in GridOptions)
                {
                    if (!ImGui.Selectable(label, state.BeatDivision == division)) continue;
                    state.BeatDivision = division;
                    changed = true;
                }
            }
        }
        ImUi.ToolTip(tooltip);
        return changed;
    }

    /// <summary>Horizontal scrollbar for the song: the thumb is the visible part, drag or click to move.</summary>
    /// <returns>True when the user moved it.</returns>
    public static bool TimeScrollbar(Vector2 pos, float width, float height, PianoRollState state, double maxTime)
    {
        var dl = ImGui.GetWindowDrawList();
        var visible = width / MathF.Max(1f, state.TimePixelsPerSecond);
        var total = Math.Max(maxTime + visible * 0.25, visible);
        var thumbW = MathF.Max(20f * ImGuiHelpers.GlobalScale, (float)(visible / total) * width);
        var travel = MathF.Max(1f, width - thumbW);
        var maxCamera = Math.Max(0.0001, total - visible);
        var thumbX = pos.X + (float)Math.Clamp(state.CameraTime / maxCamera, 0, 1) * travel;

        ImGui.SetCursorScreenPos(pos);
        ImGui.InvisibleButton("##timeScrollbar", new Vector2(MathF.Max(1f, width), height));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        var moved = false;

        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            var mx = ImGui.GetIO().MousePos.X;
            if (mx < thumbX || mx > thumbX + thumbW)
            {
                SetCameraTime(state, (mx - pos.X - thumbW * 0.5f) / travel * maxCamera, maxTime);
                moved = true;
            }
        }
        else if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f))
        {
            SetCameraTime(state, state.CameraTime + ImGui.GetIO().MouseDelta.X / travel * maxCamera, maxTime);
            moved = true;
        }

        var rounding = height * 0.5f;
        dl.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(ImGuiCol.ScrollbarBg), rounding);
        var thumbColor = active ? ImGuiCol.ScrollbarGrabActive : hovered ? ImGuiCol.ScrollbarGrabHovered : ImGuiCol.ScrollbarGrab;
        dl.AddRectFilled(new Vector2(thumbX, pos.Y), new Vector2(thumbX + thumbW, pos.Y + height), ImGui.GetColorU32(thumbColor), rounding);
        return moved;
    }

    // ==================== Drawing ====================

    /// <summary>Fill of the key under the mouse.</summary>
    public static uint HoveredKeyColor(int note) => ImGui.GetColorU32(PianoKeyboard.IsBlack(note)
        ? new Vector4(0.38f, 0.45f, 0.55f, 1f)
        : new Vector4(0.55f, 0.72f, 0.97f, 1f));

    /// <summary>Darkens the rows outside the playable C3-C6 range.</summary>
    public static void DrawPlayableBandShade(PianoRenderContext ctx, PianoRollState state)
    {
        if (!state.ShowC3C6Range)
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

    /// <summary>Vertical line at a time. Returns its x, or null when it is out of view.</summary>
    public static float? DrawTimeLine(PianoRenderContext ctx, double seconds, uint color)
    {
        var x = ctx.GetTimeX(seconds);
        if (x < ctx.X - 1 || x > ctx.X + ctx.Width + 1) return null;
        x = Math.Max(x, ctx.X);
        ctx.DrawList.AddLine(new Vector2(x, ctx.Y), new Vector2(x, ctx.Y + ctx.Height), color, 2f);
        return x;
    }

    /// <summary>Vertical line at a time with a text at the top, <paramref name="row"/> text rows down.</summary>
    public static void DrawLabeledTimeLine(PianoRenderContext ctx, double seconds, string label, uint color, int row = 0)
    {
        if (DrawTimeLine(ctx, seconds, color) is not { } x) return;
        var labelSize = ImGui.CalcTextSize(label);
        var labelPos = new Vector2(x + 3f, ctx.Y + 2f + labelSize.Y * row);
        ctx.DrawList.AddRectFilled(labelPos - new Vector2(1f, 1f), labelPos + labelSize + new Vector2(2f, 1f), 0xA0000000);
        ctx.DrawList.AddText(labelPos, color, label);
    }

    /// <summary>Size of the instrument icon of a program change marker, with the note height.</summary>
    public static float ProgramIconSize(PianoRollState state) => Math.Clamp(state.NoteMinHeight * 2f, 14f, 32f) * ImGuiHelpers.GlobalScale;

    public static void DrawGameIcon(ImDrawListPtr drawList, uint iconId, Vector2 pos, float size)
    {
        try
        {
            var handle = DalamudApi.TextureProvider.GetFromGameIcon(iconId).GetWrapOrEmpty().Handle;
            if (handle != nint.Zero)
                drawList.AddImage(handle, pos, pos + new Vector2(size));
        }
        catch { /* ignore missing icons */ }
    }
}
