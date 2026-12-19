using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// The party leader's ensemble assignment (toolbar + tracks per performer) in its own window. Detached
/// (<see cref="PanelWindowState"/>): the main window's Ensemble view points to it until docked back, and the main
/// window shows the Tracks view meanwhile.
/// </summary>
internal sealed class EnsembleWindow : ThemedWindow
{
    private readonly TrackListPanel _trackList;
    private readonly Configuration _config;

    // "###EnsembleWindow" keeps the position and size saved by the former Ensemble window
    public EnsembleWindow(TrackListPanel trackList, Configuration config) : base($"{Language.main_ensemble}###EnsembleWindow")
    {
        _trackList = trackList;
        _config = config;
        PanelWindowState.AddDockBackButton(this, config, PanelWindowState.Ensemble);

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
        _config.SetDetached(PanelWindowState.Ensemble, true);
    }

    public override void Draw()
    {
        if (!TrackListPanel.CanAssignEnsemble)
        {
            ImUi.TextMuted(Language.main_ensemble_leader_only);
            return;
        }

        _trackList.DrawHeader(TrackListMode.Ensemble);
        ImGui.Separator();
        _trackList.DrawRows(TrackListMode.Ensemble, inline: false);
    }
}
