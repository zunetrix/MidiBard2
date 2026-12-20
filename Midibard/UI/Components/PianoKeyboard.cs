using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;

using MidiBard.Control.MidiControl.Editing;

namespace MidiBard;

/// <summary>Colors of a <see cref="PianoKeyboard"/> (ImGui U32).</summary>
public readonly record struct PianoKeyColors(uint White, uint Black, uint Border, uint WhiteText, uint BlackText)
{
    private static uint ToU32(float r, float g, float b, float a) =>
        (uint)(r * 255f + 0.5f) | ((uint)(g * 255f + 0.5f) << 8) | ((uint)(b * 255f + 0.5f) << 16) | ((uint)(a * 255f + 0.5f) << 24);

    /// <summary>Plain ivory and black keys.</summary>
    public static readonly PianoKeyColors Neutral = new(
        ToU32(0.92f, 0.92f, 0.92f, 1f), ToU32(0.12f, 0.12f, 0.12f, 1f), ToU32(0f, 0f, 0f, 0.45f),
        ToU32(0.33f, 0.33f, 0.33f, 1f), ToU32(0.85f, 0.85f, 0.85f, 1f));
}

/// <summary>
/// Piano keyboard drawn with real key shapes: black keys shorter and on top of the white ones. Horizontal (keys side
/// by side, the Live Input window) or vertical (next to a piano roll, one key per grid row).
/// </summary>
public static class PianoKeyboard
{
    /// <summary>Length of a black key as a fraction of a white key.</summary>
    public const float BlackKeyLength = 0.6f;

    private static readonly bool[] BlackInOctave = [false, true, false, true, false, false, true, false, true, false, true, false];
    private static readonly string[] Labels = BuildLabels();
    private static readonly Vector2[] LabelSizes = new Vector2[128];
    private static bool _labelSizesReady;

    public static bool IsBlack(int note) => BlackInOctave[((note % 12) + 12) % 12];

    /// <summary>Note name with octave, middle C (60) = C4.</summary>
    public static string Label(int note) => Labels[Math.Clamp(note, 0, 127)];

    private static string[] BuildLabels()
    {
        var labels = new string[128];
        for (var i = 0; i < 128; i++)
            labels[i] = MidiForgeNotePrimitives.GetMidiNoteName(i);
        return labels;
    }

    private static Vector2 LabelSize(int note)
    {
        if (!_labelSizesReady)
        {
            for (var i = 0; i < 128; i++)
                LabelSizes[i] = ImGui.CalcTextSize(Labels[i]);
            _labelSizesReady = true;
        }
        return LabelSizes[note];
    }

    private static bool Inside(Vector2 p, Vector2 min, Vector2 max) => p.X >= min.X && p.X < max.X && p.Y >= min.Y && p.Y < max.Y;

    // ==================== Horizontal ====================

    /// <summary>Key positions of a horizontal keyboard from <paramref name="low"/> to <paramref name="high"/>.</summary>
    public sealed class HorizontalLayout
    {
        private readonly float[] _left = new float[128];

        public int Low { get; }
        public int High { get; }
        public float WhiteWidth { get; }
        public float BlackWidth { get; }
        public float X { get; }
        public float Width { get; }

        public HorizontalLayout(float x, float width, int low, int high, float minWhiteWidth = 6f)
        {
            Low = Math.Clamp(low, 0, 127);
            High = Math.Clamp(high, Low, 127);
            X = x;

            var whiteCount = 0;
            for (var n = Low; n <= High; n++)
                if (!IsBlack(n)) whiteCount++;

            WhiteWidth = MathF.Max(minWhiteWidth, width / Math.Max(1, whiteCount));
            BlackWidth = WhiteWidth * 0.62f;

            var wx = x;
            for (var n = Low; n <= High; n++)
            {
                if (IsBlack(n))
                {
                    _left[n] = wx - BlackWidth / 2;
                }
                else
                {
                    _left[n] = wx;
                    wx += WhiteWidth;
                }
            }
            Width = wx - x;
        }

        public float KeyLeft(int note) => _left[Math.Clamp(note, Low, High)];

        public float KeyRight(int note)
        {
            note = Math.Clamp(note, Low, High);
            return _left[note] + (IsBlack(note) ? BlackWidth : WhiteWidth);
        }
    }

    /// <summary>
    /// Draws a horizontal keyboard at <paramref name="top"/>. <paramref name="fill"/> overrides a key's color (null keeps
    /// the default). C keys are labeled when they are wide enough. Returns the key under the mouse, or -1.
    /// </summary>
    public static int DrawHorizontal(ImDrawListPtr draw, HorizontalLayout layout, float top, float height, PianoKeyColors colors,
        Func<int, uint?>? fill = null)
    {
        var mouse = ImGui.GetMousePos();
        var hovered = -1;
        var showLabels = layout.WhiteWidth > 9f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var lineHeight = ImGui.GetTextLineHeight();

        for (var n = layout.Low; n <= layout.High; n++)
        {
            if (IsBlack(n)) continue;
            var min = new Vector2(layout.KeyLeft(n), top);
            var max = new Vector2(layout.KeyLeft(n) + layout.WhiteWidth - 1, top + height);
            draw.AddRectFilled(min, max, fill?.Invoke(n) ?? colors.White, 2f);
            if (showLabels && n % 12 == 0)
                draw.AddText(new Vector2(min.X + 2, max.Y - lineHeight - 2), colors.WhiteText, Labels[n]);
            if (Inside(mouse, min, max)) hovered = n;
        }

        var blackHeight = height * BlackKeyLength;
        for (var n = layout.Low; n <= layout.High; n++)
        {
            if (!IsBlack(n)) continue;
            var min = new Vector2(layout.KeyLeft(n), top);
            var max = new Vector2(layout.KeyLeft(n) + layout.BlackWidth, top + blackHeight);
            draw.AddRectFilled(min, max, fill?.Invoke(n) ?? colors.Black, 2f);
            if (Inside(mouse, min, max)) hovered = n;
        }

        return hovered;
    }

    // ==================== Vertical ====================

    /// <summary>
    /// Draws a vertical keyboard for the notes <paramref name="firstNote"/>..<paramref name="lastNote"/>, higher notes on
    /// top, each key on its own row (<paramref name="noteTop"/>, <paramref name="noteHeight"/>) so it lines up with a piano
    /// roll grid. Labels
    /// follow the zoom: none under 10 px rows, C only up to 15 px, every key above. Returns the key under the mouse, or -1.
    /// </summary>
    public static int DrawVertical(ImDrawListPtr draw, float x, float width, int firstNote, int lastNote, Func<int, float> noteTop,
        float noteHeight, PianoKeyColors colors, Func<int, uint?>? fill = null)
    {
        var mouse = ImGui.GetMousePos();
        var hovered = -1;
        var blackWidth = width * BlackKeyLength;
        var lo = Math.Max(0, firstNote - 1);
        var hi = Math.Min(127, lastNote + 1);

        // every key sits on its own row, so it lines up with the grid: white rows are white keys; black rows are a
        // shorter black key with the white of the neighbouring keys past it
        const float rounding = 2f;
        for (var n = lo; n <= hi; n++)
        {
            var rowTop = noteTop(n);
            var min = new Vector2(x, rowTop);
            var max = new Vector2(x + width - 1, rowTop + noteHeight - 1);
            if (IsBlack(n))
            {
                draw.AddRectFilled(new Vector2(x + blackWidth, rowTop), max, colors.White);
                draw.AddRectFilled(min, new Vector2(x + blackWidth, max.Y), fill?.Invoke(n) ?? colors.Black, rounding);
                if (Inside(mouse, min, new Vector2(x + blackWidth, rowTop + noteHeight))) hovered = n;
            }
            else
            {
                draw.AddRectFilled(min, max, fill?.Invoke(n) ?? colors.White, rounding);
                if (Inside(mouse, min, new Vector2(x + width, rowTop + noteHeight))) hovered = n;
            }

            // separator between octaves (B | C), like the gap between white keys
            if (n % 12 == 0)
                draw.AddLine(new Vector2(x, rowTop + noteHeight - 1), new Vector2(x + width, rowTop + noteHeight - 1), colors.Border);
        }

        // past a black key: the white key whose half of the row is under the mouse
        if (hovered < 0 && mouse.X >= x + blackWidth && mouse.X < x + width)
        {
            for (var n = lo; n <= hi; n++)
            {
                if (!IsBlack(n)) continue;
                var rowTop = noteTop(n);
                if (mouse.Y < rowTop || mouse.Y >= rowTop + noteHeight) continue;
                hovered = mouse.Y < rowTop + noteHeight / 2 ? n + 1 : n - 1;
                break;
            }
        }

        // labels on each note's own row: white keys on the right part (past the black keys), black keys inside
        if (noteHeight >= 10f)
        {
            const float padding = 6f;
            for (var n = lo; n <= hi; n++)
            {
                if (noteHeight <= 15f && n % 12 != 0) continue;
                var size = LabelSize(n);
                var black = IsBlack(n);
                var right = black ? x + blackWidth : x + width;
                var y = noteTop(n) + (noteHeight - size.Y) * 0.5f;
                draw.AddText(new Vector2(right - size.X - padding, y), black ? colors.BlackText : colors.WhiteText, Labels[n]);
            }
        }

        return hovered;
    }
}
