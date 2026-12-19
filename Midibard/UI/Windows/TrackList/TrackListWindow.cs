using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// The tracks this client plays (the solo track list) in their own window. Detached (<see cref="PanelWindowState"/>):
/// the main window's Tracks view points to it until docked back. The party leader's ensemble assignment has its own
/// window, <see cref="EnsembleWindow"/>.
/// </summary>
internal sealed class TrackListWindow : ThemedWindow
{
    private readonly TrackListPanel _trackList;
    private readonly Configuration _config;

    public TrackListWindow(TrackListPanel trackList, Configuration config) : base($"{Language.main_tracks}###TrackListWindow")
    {
        _trackList = trackList;
        _config = config;
        PanelWindowState.AddDockBackButton(this, config, PanelWindowState.Tracks);

        Size = ImGuiHelpers.ScaledVector2(400, 300);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(300, 200),
        };
    }

    // opened here (menu, notice): the view stays in this window until docked back
    public override void OnOpen()
    {
        base.OnOpen();
        _config.SetDetached(PanelWindowState.Tracks, true);
    }

    public override void Draw() => _trackList.DrawRows(TrackListMode.Solo, inline: false);
}
