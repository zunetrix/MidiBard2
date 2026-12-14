using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// The track list (the solo tracks, or the party leader's ensemble assignment) in its own window, titled by the mode.
/// While it is open, the main window's Tracks / Ensemble view points to it.
/// </summary>
internal sealed class TrackListWindow : ThemedWindow
{
    private readonly TrackListPanel _trackList;

    // "###EnsembleWindow" keeps the position and size saved when this was the Ensemble window
    public TrackListWindow(TrackListPanel trackList) : base($"{Language.main_tracks}###EnsembleWindow")
    {
        _trackList = trackList;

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
