using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;

namespace MidiBard;

internal partial class PianoRollWindow
{
    /// <summary>Keys next to the roll; returns the key under the mouse, or -1.</summary>
    internal int DrawPianoKeys(PianoRenderContext ctx, Func<int, uint?>? fill = null) =>
        PianoKeyboard.DrawVertical(ctx.DrawList, ctx.PianoKeysX, ctx.PianoKeyWidth, ctx.FirstVisibleNote, ctx.LastVisibleNote,
            ctx.GetNoteTopY, ctx.View.NoteHeight, PianoKeyColors.Neutral, fill);

    internal static unsafe Vector4 GetTrackColor(int index, int maxTracks)
    {
        float h = index / (float)System.Math.Max(1, maxTracks);
        Vector4 color = Vector4.One;
        ImGui.ColorConvertHSVtoRGB(h, 0.8f, 1f, &color.X, &color.Y, &color.Z);
        return color;
    }
}
