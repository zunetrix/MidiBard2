using System;
using System.Collections.Generic;

namespace MidiBard;

/// <summary>Builds track names from the parts the inspector edits: the instrument name and the octave suffix.</summary>
internal static class MidiEditorTrackNaming
{
    public const int MinOctave = -4;
    public const int MaxOctave = 4;

    /// <summary>The octaves of the name's suffix ("Harp+1" = 1, "Lute-2" = -2).</summary>
    public static int GetOctave(string? trackName)
        => TrackNameParser.GetTranspose(trackName ?? string.Empty) / 12;

    /// <summary>
    /// The name with its octave suffix replaced, none for 0. The suffix goes after the instrument name, before any
    /// other text ("Saxophone +1 a"), or at the end when the name has no instrument.
    /// </summary>
    public static string WithOctave(string? trackName, int octaves)
    {
        var baseName = TrackNameParser.RemoveTranspose(trackName ?? string.Empty).Trim();
        octaves = Math.Clamp(octaves, MinOctave, MaxOctave);
        if (octaves == 0)
            return baseName;
        var suffix = octaves.ToString("+0;-0");
        if (baseName.Length == 0)
            return suffix;
        if (!TrackNameParser.TryFindInstrumentName(baseName, out _, out var index, out var length))
            return $"{baseName} {suffix}";

        // keep what is written together with the instrument ("Violin2 b" = "Violin2 +1 b")
        var end = index + length;
        while (end < baseName.Length && !char.IsWhiteSpace(baseName[end]))
            end++;
        return $"{baseName[..end]} {suffix}{baseName[end..]}";
    }

    /// <summary>
    /// The name an instrument pick gives: the picked name with the current octave suffix. A picked name that has
    /// its own suffix ("BassDrum+2") keeps it.
    /// </summary>
    public static string WithPickedInstrument(string pickedName, string? currentName)
        => TrackNameParser.GetTranspose(pickedName) != 0
            ? pickedName
            : WithOctave(pickedName, GetOctave(currentName));
}

/// <summary>Vertical (pitch) view math for the editor piano roll.</summary>
internal static class MidiEditorPitchView
{
    public const int PlayableLow = 48;   // C3
    public const int PlayableHigh = 84;  // C6
    public const float MinReadableNoteHeight = 9f;

    /// <summary>
    /// Note height and top note that fit the notes low..high (inclusive) plus <paramref name="marginNotes"/> above
    /// and below in <paramref name="height"/> pixels. When that would make notes shorter than
    /// <paramref name="minNoteHeight"/>, the minimum height is used and the view centers on the range.
    /// </summary>
    public static (float NoteHeight, float TopNote) Fit(
        float height,
        int low,
        int high,
        float minNoteHeight = MinReadableNoteHeight,
        float maxNoteHeight = 40f,
        float marginNotes = 1f)
    {
        if (high < low)
            (low, high) = (high, low);

        height = MathF.Max(1f, height);
        var keys = high - low + 1 + marginNotes * 2f;
        var noteHeight = Math.Clamp(height / keys, minNoteHeight, maxNoteHeight);
        var visibleNotes = height / noteHeight;
        var center = (low + high + 1) * 0.5f;
        var top = Math.Clamp(center + visibleNotes * 0.5f, MathF.Min(visibleNotes, 128f), 128f);
        return (noteHeight, top);
    }
}

public enum EditorMouseTool
{
    Pointer,
    Pencil,
    Eraser,
    Hand,
    ContextMenu,
}

public enum EditorToolAction
{
    None,
    Select,
    Move,
    ResizeStart,
    ResizeEnd,
    BoxSelect,
    Draw,
    Erase,
    Pan,
    ContextMenu,
}

public enum EditorHitZone
{
    None,
    Body,
    StartEdge,
    EndEdge,
}

/// <summary>What a press of the mouse does with a tool, on what it hits.</summary>
internal static class MidiEditorToolMapping
{
    public static readonly EditorMouseTool[] LeftTools =
    [
        EditorMouseTool.Pointer,
        EditorMouseTool.Pencil,
        EditorMouseTool.Eraser,
        EditorMouseTool.Hand,
    ];

    public static readonly EditorMouseTool[] RightTools =
    [
        EditorMouseTool.ContextMenu,
        EditorMouseTool.Pointer,
        EditorMouseTool.Pencil,
        EditorMouseTool.Eraser,
        EditorMouseTool.Hand,
    ];

    public static EditorToolAction Resolve(EditorMouseTool tool, EditorHitZone hit, bool altHeld = false)
    {
        // Alt turns the pointer into the pencil (the old shortcut).
        if (altHeld && tool == EditorMouseTool.Pointer)
            tool = EditorMouseTool.Pencil;

        return tool switch
        {
            EditorMouseTool.Pointer => hit switch
            {
                EditorHitZone.Body => EditorToolAction.Move,
                EditorHitZone.StartEdge => EditorToolAction.ResizeStart,
                EditorHitZone.EndEdge => EditorToolAction.ResizeEnd,
                _ => EditorToolAction.BoxSelect,
            },
            EditorMouseTool.Pencil => hit switch
            {
                EditorHitZone.None => EditorToolAction.Draw,
                EditorHitZone.StartEdge => EditorToolAction.ResizeStart,
                EditorHitZone.EndEdge => EditorToolAction.ResizeEnd,
                _ => EditorToolAction.Move,
            },
            EditorMouseTool.Eraser => EditorToolAction.Erase,
            EditorMouseTool.Hand => EditorToolAction.Pan,
            EditorMouseTool.ContextMenu => EditorToolAction.ContextMenu,
            _ => EditorToolAction.None,
        };
    }

    public static string GetLabel(EditorMouseTool tool) => tool switch
    {
        EditorMouseTool.Pointer => "Pointer",
        EditorMouseTool.Pencil => "Pencil",
        EditorMouseTool.Eraser => "Eraser",
        EditorMouseTool.Hand => "Hand (pan)",
        EditorMouseTool.ContextMenu => "Context menu",
        _ => tool.ToString(),
    };
}

/// <summary>One horizontal run of a lane thumbnail: pixel columns X0..X1 (exclusive) of pitch row Row.</summary>
internal readonly record struct LaneThumbnailRun(int X0, int X1, int Row);

/// <summary>
/// Downsamples a track's notes to a grid of pixel columns × pitch rows and run-length encodes it, so a lane draws
/// one rect per run instead of one per note. The pitch rows cover <c>lowNote..highNote</c>, the same range for
/// every lane of a song, so heights compare across tracks.
/// </summary>
internal static class MidiEditorLaneThumbnail
{
    public static LaneThumbnailRun[] Build(
        IReadOnlyList<(double Start, double End, int Note)> notes,
        int width,
        int rows,
        double totalSeconds,
        int lowNote,
        int highNote)
    {
        if (notes.Count == 0 || width <= 0 || rows <= 0 || totalSeconds <= 0 || highNote < lowNote)
            return [];

        var span = Math.Max(1, highNote - lowNote + 1);
        var rowCount = Math.Min(rows, span);
        var cells = new bool[rowCount, width];
        var secondsPerPixel = totalSeconds / width;

        foreach (var n in notes)
        {
            var x0 = (int)(n.Start / secondsPerPixel);
            var x1 = (int)Math.Ceiling(n.End / secondsPerPixel);
            if (x1 <= x0) x1 = x0 + 1;
            x0 = Math.Clamp(x0, 0, width - 1);
            x1 = Math.Clamp(x1, x0 + 1, width);
            // row 0 = highest pitch, so it draws at the top of the lane
            var row = rowCount - 1 - (int)((long)(n.Note - lowNote) * rowCount / span);
            row = Math.Clamp(row, 0, rowCount - 1);
            for (var x = x0; x < x1; x++)
                cells[row, x] = true;
        }

        var runs = new List<LaneThumbnailRun>();
        for (var row = 0; row < rowCount; row++)
        {
            var x = 0;
            while (x < width)
            {
                if (!cells[row, x]) { x++; continue; }
                var start = x;
                while (x < width && cells[row, x]) x++;
                runs.Add(new LaneThumbnailRun(start, x, row));
            }
        }

        return runs.ToArray();
    }

    /// <summary>Rows the thumbnail uses for <paramref name="rows"/> requested and the given pitch span.</summary>
    public static int GetRowCount(int rows, int lowNote, int highNote)
        => Math.Max(1, Math.Min(rows, highNote - lowNote + 1));
}
