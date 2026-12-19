using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// The main window's Music controls view in its own window. Detached (<see cref="PanelWindowState"/>): the view in the
/// main window points to it until docked back.
/// </summary>
internal sealed class MusicControlWindow : ThemedWindow
{
    private readonly WindowManager _windows;

    private readonly Configuration _config;

    public MusicControlWindow(WindowManager windows, Configuration config) : base($"{Language.main_music_controls}###MusicControlWindow")
    {
        _windows = windows;
        _config = config;
        PanelWindowState.AddDockBackButton(this, config, PanelWindowState.Music);

        Size = ImGuiHelpers.ScaledVector2(360, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(300, 200),
        };
    }

    // opened here: the view stays in this window until docked back
    public override void OnOpen()
    {
        base.OnOpen();
        _config.SetDetached(PanelWindowState.Music, true);
    }

    // the controls belong to the main window (its services and reset helpers): it draws them here
    public override void Draw() => _windows.Get<MainWindow>().DrawMusicControlPanel();
}
