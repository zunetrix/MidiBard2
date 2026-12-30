using System;
using System.Numerics;

namespace MidiBard;

internal partial class PianoRollWindow
{
    internal void DrawNoteGrid(PianoRenderContext ctx, PianoRollState state)
    {
        uint darkColor = state.GridDarkColorU32;
        uint lightColor = state.GridLightColorU32;
        uint lineColor = state.GridLineColorU32;

        int lo = ctx.View.StartNote < 0 ? 0 : ctx.View.StartNote;
        int hi = ctx.View.EndNote > 127 ? 127 : ctx.View.EndNote;

        for (int note = lo; note <= hi; note++)
        {
            float noteY = ctx.GetNoteTopY(note);
            uint rowColor = IsBlackKey[note % 12] ? darkColor : lightColor;

            ctx.DrawList.AddRectFilled(
                new Vector2(ctx.X, noteY),
                new Vector2(ctx.X + ctx.Width, noteY + ctx.View.NoteHeight),
                rowColor);

            ctx.DrawList.AddLine(
                new Vector2(ctx.X, noteY),
                new Vector2(ctx.X + ctx.Width, noteY),
                lineColor);
        }
    }

    /// <summary>The visible tracks; while one is focused, it is drawn over the others as ghost notes.</summary>
    private void DrawNotes(PianoRenderContext ctx)
    {
        PrepareNoteLabels(State);
        foreach (var track in State.Tracks)
        {
            if (track.Visible && !IsShownInFront(track))
                DrawGhostNotes(ctx, track, (track.AutoColorU32 & 0x00FFFFFFu) | 0x55000000u);
        }
        foreach (var track in State.Tracks)
        {
            if (IsShownInFront(track))
                DrawTrackNotes(ctx, track);
        }
    }

    private void DrawTrackNotes(PianoRenderContext ctx, TrackDisplayState track)
    {
        var notes = track.Notes;
        // Step back 200 notes to catch long notes that started before the viewport.
        int lastIdx = BinarySearchNoteUpper(notes, ctx.View.EndTime);
        int firstIdx = Math.Max(0, BinarySearchNoteLower(notes, ctx.View.StartTime) - 200);

        for (int ni = firstIdx; ni < lastIdx; ni++)
        {
            var (start, end, noteNum) = notes[ni];
            if (end < ctx.View.StartTime) continue;

            int displayNote = track.GetDisplayNote(noteNum);
            if (!ctx.IsNoteVisible(start, end, displayNote))
                continue;

            Vector2 min = ctx.NoteRectMin(start, displayNote);
            Vector2 max = ctx.NoteRectMax(end, displayNote);
            if (max.X - min.X < 2f) max.X = min.X + 2f;
            max.Y -= 2f;

            var outOfRange = State.ShowC3C6Range && !PianoRollCanvas.IsPlayable(displayNote);
            DrawSingleNote(ctx, min, max, displayNote, track.AutoColorU32, State, outOfRange ? PianoRollCanvas.OutOfRangeOutlineU32 : 0u);
        }
    }

    /// <summary>
    /// Draws one track dimmed, in one color, without borders or labels (the editor's ghost notes). Uses the same
    /// binary search as <see cref="DrawTrackNotes"/>, so only the notes in view cost anything.
    /// </summary>
    internal void DrawGhostNotes(PianoRenderContext ctx, TrackDisplayState track, uint color)
    {
        var notes = track.Notes;
        if (notes is not { Length: > 0 })
            return;

        int lastIdx = BinarySearchNoteUpper(notes, ctx.View.EndTime);
        int firstIdx = Math.Max(0, BinarySearchNoteLower(notes, ctx.View.StartTime) - 200);
        var dl = ctx.DrawList;

        for (int ni = firstIdx; ni < lastIdx; ni++)
        {
            var (start, end, noteNum) = notes[ni];
            if (end < ctx.View.StartTime) continue;

            int displayNote = track.GetDisplayNote(noteNum);
            if (!ctx.IsNoteVisible(start, end, displayNote))
                continue;

            Vector2 min = ctx.NoteRectMin(start, displayNote);
            Vector2 max = ctx.NoteRectMax(end, displayNote);
            if (max.X - min.X < 2f) max.X = min.X + 2f;
            max.Y -= 2f;

            dl.PrimReserve(6, 4);
            dl.PrimRect(min, max, color);
        }
    }

    /// <summary>Call once per frame before <see cref="DrawSingleNote"/> when labels are on.</summary>
    internal void PrepareNoteLabels(PianoRollState state)
    {
        if (state.ShowNoteLabel)
            EnsureNoteLabelSizes();
    }

    /// <summary>One note body with the border and label options of <paramref name="state"/>, and an optional outline.</summary>
    internal static void DrawSingleNote(
        PianoRenderContext ctx,
        Vector2 min,
        Vector2 max,
        int displayNote,
        uint color,
        PianoRollState state,
        uint outlineColor = 0)
    {
        var dl = ctx.DrawList;
        float noteWidth = max.X - min.X;

        dl.PrimReserve(6, 4);
        dl.PrimRect(min, max, color);

        var borderColor = outlineColor != 0 ? outlineColor : state.NoteBorderColorU32;
        if ((state.ShowNoteBorder || outlineColor != 0) && noteWidth >= 3f && max.Y - min.Y >= 4f)
        {
            dl.PrimReserve(24, 16);
            dl.PrimRect(new Vector2(min.X, min.Y), new Vector2(max.X, min.Y + 1f), borderColor);
            dl.PrimRect(new Vector2(min.X, max.Y - 1f), new Vector2(max.X, max.Y), borderColor);
            dl.PrimRect(new Vector2(min.X, min.Y), new Vector2(min.X + 1f, max.Y), borderColor);
            dl.PrimRect(new Vector2(max.X - 1f, min.Y), new Vector2(max.X, max.Y), borderColor);
        }

        if (state.ShowNoteLabel && (uint)displayNote < 128u)
        {
            float noteHeight = max.Y - min.Y;
            if (noteHeight > 15f && noteWidth > NoteLabelSizes[displayNote].X + 4f)
                dl.AddText(new Vector2(min.X + 2f, min.Y + 1f), state.NoteLabelColorU32, NoteLabels[displayNote]);
        }
    }
}
