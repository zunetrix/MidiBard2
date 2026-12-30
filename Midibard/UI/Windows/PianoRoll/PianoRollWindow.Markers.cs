using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Extensions.Time;
using MidiBard.Util;

namespace MidiBard;

internal partial class PianoRollWindow
{
    private void DrawPlaybackCursor(PianoRenderContext ctx)
    {
        float cursorX = ctx.GetTimeX(State.TimelinePos);
        ctx.DrawList.AddLine(
            new Vector2(cursorX, ctx.Y),
            new Vector2(cursorX, ctx.Y + ctx.Height),
            ImGui.ColorConvertFloat4ToU32(Style.Colors.RedVivid), 3f);
    }

    /// <summary>
    /// A line in the color of the track with the icon of the instrument (or the program number) at the top. Icons that
    /// would cover each other go one below the other.
    /// </summary>
    /// <returns>The program change under the mouse.</returns>
    private PianoRollProgramChange? DrawProgramChangeMarkers(PianoRenderContext ctx, bool canvasHovered)
    {
        PianoRollProgramChange? hovered = null;
        var mouse = ImGui.GetIO().MousePos;
        var iconSize = PianoRollCanvas.ProgramIconSize(State);
        // below the texts of the bar numbers and tempo markers
        var top = ctx.Y + 2f + ImGui.GetTextLineHeight();
        var rows = Math.Max(1, (int)((ctx.Y + ctx.Height - top) / iconSize));
        var row = 0;
        var lastX = float.NegativeInfinity;

        foreach (var change in _shownProgramChanges)
        {
            if (PianoRollCanvas.DrawTimeLine(ctx, change.Seconds, (State.Tracks[change.Track].AutoColorU32 & 0x00FFFFFFu) | 0x8C000000u) is not { } x)
                continue;

            row = x - lastX < iconSize ? (row + 1) % rows : 0;
            lastX = x;
            var min = new Vector2(x - iconSize * 0.5f, top + row * iconSize);
            var max = min + new Vector2(iconSize);
            if (change.Instrument != 0 && change.Instrument < InstrumentHelper.Instruments.Length)
            {
                PianoRollCanvas.DrawGameIcon(ctx.DrawList, InstrumentHelper.Instruments[change.Instrument].IconId, min, iconSize);
            }
            else
            {
                var label = $"{change.Program + 1}";
                ctx.DrawList.AddRectFilled(min, max, 0xA0000000, 3f);
                ctx.DrawList.AddText(min + (new Vector2(iconSize) - ImGui.CalcTextSize(label)) * 0.5f, 0xFFFFFFFF, label);
            }

            if (canvasHovered && mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y)
                hovered = change;
        }

        return hovered;
    }

    private void DrawTempoMarkers(PianoRenderContext ctx)
    {
        if (_tempoMap == null) return;
        foreach (var change in _tempoMap.GetTempoChanges())
        {
            var seconds = TimeConverter.ConvertTo<MetricTimeSpan>(change.Time, _tempoMap).GetTotalSeconds();
            PianoRollCanvas.DrawLabeledTimeLine(ctx, seconds, $"{change.Value.BeatsPerMinute:0.#} BPM", PianoRollCanvas.TempoMarkerColor);
        }
    }

    internal void DrawRangeMarkers(PianoRenderContext ctx, PianoRollState state)
    {
        if (!state.ShowC3C6Range)
            return;

        const int C3 = 48;
        const int C6 = 84;

        DrawHorizontalMarker(ctx, C3, alignBottom: true);
        DrawHorizontalMarker(ctx, C6, alignBottom: false);
    }

    private void DrawHorizontalMarker(PianoRenderContext ctx, int note, bool alignBottom)
    {
        float noteY = alignBottom
            ? ctx.GetNoteBottomY(note)
            : ctx.GetNoteTopY(note);

        if (noteY < ctx.Y || noteY > ctx.Y + ctx.Height)
            return;

        ctx.DrawList.AddLine(
            new Vector2(ctx.X, noteY),
            new Vector2(ctx.X + ctx.Width, noteY),
            ImGui.ColorConvertFloat4ToU32(Style.Colors.Yellow),
            3f);
    }

    private void DrawVerticalMarker(
        PianoRenderContext ctx,
        double start,
        double end,
        uint color,
        float thickness = 1f)
    {
        if (end < ctx.View.StartTime || start > ctx.View.EndTime)
            return;

        float x1 = ctx.GetTimeX(start);
        float x2 = ctx.GetTimeX(end);

        float minX = ctx.X;
        float maxX = ctx.X + ctx.Width;

        x1 = Math.Max(x1, minX);
        x2 = Math.Min(x2, maxX);

        if (x2 <= x1)
            return;

        float top = ctx.Y;
        float bottom = ctx.Y + ctx.Height;

        ctx.DrawList.AddRectFilled(
            new Vector2(x1, top),
            new Vector2(x2, bottom),
            color);

        ctx.DrawList.AddRect(
            new Vector2(x1, top),
            new Vector2(x2, bottom),
            color,
            0f,
            ImDrawFlags.None,
            thickness);
    }

    internal void DrawVoiceLimitRegions(PianoRenderContext ctx, System.Collections.Generic.List<(double start, double end, int noteCount)> regions)
    {
        foreach (var r in regions)
            DrawVerticalMarker(ctx, r.start, r.end, VoiceLimitMarkU32);
    }
}
