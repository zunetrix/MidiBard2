using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// The track list (the solo tracks, or the party leader's ensemble assignment) in its own window, titled by the mode.
/// Detached (<see cref="PanelWindowState"/>): the main window's Tracks / Ensemble view points to it until docked back.
/// </summary>
internal sealed class TrackListWindow : ThemedWindow
{
    private readonly TrackListPanel _trackList;
    private readonly Configuration _config;

    // "###EnsembleWindow" keeps the position and size saved when this was the Ensemble window
    public TrackListWindow(TrackListPanel trackList, Configuration config) : base($"{Language.main_tracks}###EnsembleWindow")
    {
        _trackList = trackList;
        _config = config;
        PanelWindowState.AddDockBackButton(this, config, PanelWindowState.TrackList);

        Size = ImGuiHelpers.ScaledVector2(400, 300);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(300, 200),
        };
    }

    public override void PreDraw()
    {
        var title = TrackListPanel.Mode == TrackListMode.Ensemble ? Language.main_ensemble : Language.main_tracks;
        WindowName = $"{title}###EnsembleWindow";
        base.PreDraw();
    }

    // opened here (menu, notice, command): the view stays in this window until docked back
    public override void OnOpen()
    {
        base.OnOpen();
        _config.SetDetached(PanelWindowState.TrackList, true);
    }

    public override void Draw()
    {
        if (_trackList.HasHeader)
        {
            _trackList.DrawHeader();
            ImGui.Separator();
        }

        _trackList.DrawRows(inline: false);
    }
}
