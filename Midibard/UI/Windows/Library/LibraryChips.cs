using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace MidiBard;

/// <summary>A summary chip of a library view header (song count, duration...).</summary>
internal readonly record struct LibraryChip(string Text, FontAwesomeIcon Icon, ImUiTone Tone, string? Tooltip = null);

internal static class LibraryChips
{
    /// <summary>
    /// Draws <paramref name="chips"/> right-aligned on the current line (call after the title, without SameLine),
    /// centered on the frame height of the buttons in that line.
    /// </summary>
    public static void DrawRightAligned(params LibraryChip[] chips)
    {
        if (chips.Length == 0) return;

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = -spacing;
        foreach (var chip in chips)
            width += ImUi.CalcBadgeSize(chip.Text, chip.Icon).X + spacing;

        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - width - 4 * ImGuiHelpers.GlobalScale);
        var lineY = ImGui.GetCursorPosY();
        var offsetY = (ImGui.GetFrameHeight() - ImUi.CalcBadgeSize("0").Y) * 0.5f;

        for (var i = 0; i < chips.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            ImGui.SetCursorPosY(lineY + offsetY);
            var chip = chips[i];
            ImUi.Badge(chip.Text, chip.Tone, chip.Icon, chip.Tooltip);
        }

        // the next line starts below the frame height, not below the shifted badges
        ImGui.SetCursorPosY(lineY + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y);
    }
}
