using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

using ZuneCommon.Ui;

namespace MidiBard;

/// <summary>The keyboard shortcuts window (Help > Keyboard Shortcuts, the keyboard button of the top bar, F1).</summary>
internal partial class MidiEditorWindow
{
    private const string ShortcutsPopupId = "Keyboard Shortcuts##MidiEditorShortcuts";
    private bool _openShortcutsRequested;

    // Keep in step with HandleGlobalEditorShortcuts, MidiEditorKeyboardShortcuts.Resolve and the piano roll's mouse
    private static readonly (string Title, ShortcutRow[] Rows)[] ShortcutSections =
    [
        ("File",
        [
            new("Ctrl+O", "Open"),
            new("Ctrl+S", "Save"),
        ]),
        ("Edit",
        [
            new("Ctrl+Z", "Undo"),
            new("Ctrl+Y / Ctrl+Shift+Z", "Redo"),
            new("Ctrl+A", "Select all notes of the track"),
            new("Ctrl+Shift+A", "Deselect all"),
            new("Ctrl+C", "Copy selected notes"),
            new("Ctrl+V", "Paste notes at the playhead"),
            new("Delete", "Delete selected notes"),
            new("Esc", "Clear selection"),
        ]),
        ("Notes",
        [
            new("Ctrl+Up / Ctrl+Down", "Transpose selected notes by an octave"),
            new("Ctrl+Left / Ctrl+Right", "Move selected notes by the grid"),
        ]),
        ("Tools and view",
        [
            new("1 / 2 / 3 / 4", "Left tool: Pointer, Pencil, Eraser, Hand"),
            new("T", "Tool menu at the mouse"),
            new("Home", "Fit C3-C6, the range the game plays"),
            new("F1", "This window"),
        ]),
        ("Mouse",
        [
            new("Middle drag / Space+Drag", "Pan"),
            new("Wheel", "Scroll up / down"),
            new("Shift+Wheel", "Scroll left / right"),
            new("Ctrl+Wheel", "Zoom time"),
            new("Alt+Wheel", "Zoom pitch"),
            new("Alt+Left click", "Draw a note (with the pointer)"),
            new("Alt+Right click", "Erase a note"),
            new("Ctrl+Click", "Add to the selection"),
            new("Shift+Drag", "Move keeping the timing"),
            new("Drag+Alt", "Move keeping the pitch (Alt after the drag starts)"),
        ]),
    ];

    private void OpenShortcutsWindow() => _openShortcutsRequested = true;

    /// <summary>Call at the window's top level, where the other popups are drawn.</summary>
    private void DrawShortcutsPopup()
    {
        if (_openShortcutsRequested)
        {
            _openShortcutsRequested = false;
            ImGui.OpenPopup(ShortcutsPopupId);
        }

        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSizeConstraints(ImGuiHelpers.ScaledVector2(420, 200),
            new Vector2(float.MaxValue, viewport.Size.Y * 0.85f));

        var open = true;
        using var popupBorder = ImUi.PushPopupBorder();
        if (!ImGui.BeginPopupModal(ShortcutsPopupId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        foreach (var (title, rows) in ShortcutSections)
        {
            ImGui.Spacing();
            ImUi.SectionLabel(title);
            ImUi.ShortcutTable($"##shortcuts{title}", rows);
        }

        ImGui.Spacing();
        ImGui.Separator();
        if (ImGui.Button("Close##shortcutsClose"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }
}
