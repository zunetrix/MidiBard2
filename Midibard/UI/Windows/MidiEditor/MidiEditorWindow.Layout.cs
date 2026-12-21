using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace MidiBard;

/// <summary>
/// Editor layout: the track list with its lanes on top (a horizontal splitter sets its height), and below it the
/// inspector / event list column next to the piano roll of the focused track.
/// </summary>
internal partial class MidiEditorWindow
{
    private bool _compactTrackRows;
    private float _trackLaneHeight; // unscaled px; 0 = the row's own height
    private float _arrangeHeight;

    private static readonly (string Label, float Height)[] TrackLaneHeights =
    [
        ("Auto", 0f),
        ("Medium", 48f),
        ("Large", 72f),
        ("Extra Large", 108f),
    ];

    /// <summary>Sets and saves the lane height (unscaled px; 0 = Auto). View menu and the button over the lanes.</summary>
    private void SetTrackLaneHeight(float height)
    {
        _trackLaneHeight = height;
        Config.MidiEditor.TrackLaneHeight = height;
        Config.PersistViewSettings();
    }

    private void DrawEditorPanels(Vector2 available)
    {
        if (available.X <= 0f || available.Y <= 0f)
            return;

        var scale = ImGuiHelpers.GlobalScale;
        EnsureEditorPanelWidths(scale);

        var lowerHeight = available.Y;
        if (_showTrackPanel)
        {
            var arrangeHeight = MidiEditorPanelLayout.ClampArrangeHeight(available.Y, _arrangeHeight, scale);
            using (_frameTimings.Measure(EditorFrameSection.Tracks))
                DrawEditorPanelChild("##MidiEditorArrange", available.X, arrangeHeight, DrawTrackListPanel);

            if (DrawHorizontalSplitter("##MidiEditorArrangeSplitter", ref arrangeHeight,
                    MidiEditorPanelLayout.MinArrangeHeight(scale),
                    MathF.Max(MidiEditorPanelLayout.MinArrangeHeight(scale), available.Y - MidiEditorPanelLayout.MinEditorHeight(scale))))
            {
                _arrangeHeight = arrangeHeight;
            }

            if (ImGui.IsItemDeactivated())
            {
                Config.MidiEditor.ArrangeHeight = _arrangeHeight;
                Config.PersistViewSettings();
            }

            lowerHeight = ImGui.GetContentRegionAvail().Y;
        }

        var showLeftColumn = _showInspector || _showEventPanel;
        var layout = MidiEditorPanelLayout.Calculate(
            available.X,
            showLeftColumn,
            showEventPanel: false,
            _trackPanelWidth,
            _eventPanelWidth,
            scale);

        if (showLeftColumn)
        {
            DrawEditorPanelChild("##MidiEditorLeftColumn", layout.TrackWidth, lowerHeight, DrawLeftColumn);
            ImGui.SameLine(0f, 0f);
            DrawEditorPanelSplitter(
                "##MidiEditorLeftColumnSplitter",
                ref _trackPanelWidth,
                MidiEditorPanelLayout.MinTrackWidth(scale),
                MidiEditorPanelLayout.MaxTrackResizeWidth(available.X, false, _eventPanelWidth, scale));
            ImGui.SameLine(0f, 0f);
        }

        DrawEditorPanelChild(
            "##MidiEditorPianoRollPanel",
            layout.PianoRollWidth,
            lowerHeight,
            DrawPianoRollPanel,
            ImGuiWindowFlags.NoScrollbar);
    }

    /// <summary>Inspector on top; the event list (View > Event List) fills the rest of the column.</summary>
    private void DrawLeftColumn()
    {
        var available = ImGui.GetContentRegionAvail();
        if (_showInspector && _showEventPanel)
        {
            DrawEditorPanelChild("##MidiEditorInspector", available.X, available.Y * 0.45f, DrawInspectorPanel);
            ImGui.Separator();
            using (_frameTimings.Measure(EditorFrameSection.EventList))
                DrawEditorPanelChild("##MidiEditorEventPanel", available.X, ImGui.GetContentRegionAvail().Y, DrawEventListPanel);
        }
        else if (_showInspector)
        {
            DrawInspectorPanel();
        }
        else
        {
            using (_frameTimings.Measure(EditorFrameSection.EventList))
                DrawEventListPanel();
        }
    }

    private void EnsureEditorPanelWidths(float scale)
    {
        if (_trackPanelWidth <= 0f)
            _trackPanelWidth = MidiEditorPanelLayout.DefaultTrackWidth(scale);
        if (_eventPanelWidth <= 0f)
            _eventPanelWidth = MidiEditorPanelLayout.DefaultEventWidth(scale);
    }

    private static void DrawEditorPanelChild(
        string id,
        float width,
        float height,
        Action draw,
        ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        using var child = ImRaii.Child(id, new Vector2(MathF.Max(1f, width), MathF.Max(1f, height)), false, flags);
        if (child)
            draw();
    }

    private static void DrawEditorPanelSplitter(
        string id,
        ref float panelWidth,
        float minWidth,
        float maxWidth)
    {
        maxWidth = MathF.Max(minWidth, maxWidth);
        using var framePadding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0f, 0f));
        ImGui.InvisibleButton(
            id,
            new Vector2(MidiEditorPanelLayout.SplitterWidth * ImGuiHelpers.GlobalScale, -1f));

        if (ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);

        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            panelWidth += ImGui.GetIO().MouseDelta.X;
            panelWidth = Math.Clamp(panelWidth, minWidth, maxWidth);
        }
    }

    /// <returns>True while the splitter is dragged (the height changed).</returns>
    private static bool DrawHorizontalSplitter(string id, ref float height, float minHeight, float maxHeight)
    {
        var thickness = MidiEditorPanelLayout.SplitterWidth * ImGuiHelpers.GlobalScale;
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.InvisibleButton(id, new Vector2(MathF.Max(1f, width), thickness));

        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        if (hovered || active)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
            ImGui.GetWindowDrawList().AddRectFilled(
                pos, pos + new Vector2(width, thickness),
                ImGui.GetColorU32(active ? ImGuiCol.SeparatorActive : ImGuiCol.SeparatorHovered));
        }

        if (!active || !ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f))
            return false;

        height = Math.Clamp(height + ImGui.GetIO().MouseDelta.Y, minHeight, MathF.Max(minHeight, maxHeight));
        return true;
    }
}
