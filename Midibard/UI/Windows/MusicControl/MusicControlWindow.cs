using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// The main window's Music controls view in its own window. While it is open, the view in the main window
/// points to it.
/// </summary>
internal sealed class MusicControlWindow : ThemedWindow
{
    private readonly WindowManager _windows;

    public MusicControlWindow(WindowManager windows) : base($"{Language.main_music_controls}###MusicControlWindow")
    {
        _windows = windows;

        Size = ImGuiHelpers.ScaledVector2(360, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(300, 200),
        };
    }

    // the controls belong to the main window (its services and reset helpers): it draws them here
    public override void Draw() => _windows.Get<MainWindow>().DrawMusicControlPanel();
}
