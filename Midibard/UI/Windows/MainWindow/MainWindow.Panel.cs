using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Resources;

namespace MidiBard;

internal partial class MainWindow
{
    /// <summary>
    /// What the area under the player shows, in menu order. Each view can also live in its own window
    /// (saved until docked back, <see cref="PanelWindowState"/>).
    /// Tracks and Ensemble are the two lists of the track list panel: picking one switches the mode
    /// (<see cref="TrackListPanel.Mode"/>). Each has its own window (<see cref="TrackListWindow"/>, <see cref="EnsembleWindow"/>),
    /// so the leader can keep Tracks here and Ensemble in its window.
    /// </summary>
    private enum PanelView
    {
        Tracks,
        Ensemble,
        Requests,
        Music,
    }

    private const string PanelViewMenuId = "##panelViewMenu";

    private static readonly PanelView[] PanelViews = Enum.GetValues<PanelView>();

    private PanelView _panelView = PanelView.Tracks;

    private bool SongRequestsOn => Config.SongRequests?.Enabled == true;

    /// <summary>The track list view of the current mode: Ensemble for the party leader, unless they picked Tracks.</summary>
    private static PanelView TrackView => TrackListPanel.Mode == TrackListMode.Ensemble ? PanelView.Ensemble : PanelView.Tracks;

    private static bool IsTrackView(PanelView view) => view is PanelView.Tracks or PanelView.Ensemble;

    /// <summary>
    /// The picked view; the track list in its current mode while the one picked is not available. While the
    /// ensemble lives in its own window, the main window shows the tracks.
    /// </summary>
    private PanelView CurrentView
    {
        get
        {
            var view = IsTrackView(_panelView) || !IsAvailable(_panelView) ? TrackView : _panelView;
            return view == PanelView.Ensemble && IsInWindow(PanelView.Ensemble) && !IsInWindow(PanelView.Tracks)
                ? PanelView.Tracks
                : view;
        }
    }

    // Requests stays available while song requests are off: its view has the switch to open them.
    private bool IsAvailable(PanelView view) => view != PanelView.Ensemble || TrackListPanel.CanAssignEnsemble;

    private void SelectView(PanelView view)
    {
        _panelView = view;
        if (IsTrackView(view) && TrackListPanel.CanAssignEnsemble)
            TrackListPanel.SoloInParty = view == PanelView.Tracks;
    }

    private string ViewLabel(PanelView view) => view switch
    {
        PanelView.Ensemble => Language.main_ensemble,
        PanelView.Requests => Language.main_song_requests,
        PanelView.Music => Language.main_music_controls,
        _ => Language.main_tracks,
    };

    private static FontAwesomeIcon ViewIcon(PanelView view) => view switch
    {
        PanelView.Ensemble => FontAwesomeIcon.Users,
        PanelView.Requests => FontAwesomeIcon.Inbox,
        PanelView.Music => FontAwesomeIcon.SlidersH,
        _ => FontAwesomeIcon.Tasks,
    };

    private static string WindowKey(PanelView view) => view switch
    {
        PanelView.Requests => PanelWindowState.Requests,
        PanelView.Music => PanelWindowState.Music,
        PanelView.Ensemble => PanelWindowState.Ensemble,
        _ => PanelWindowState.Tracks,
    };

    /// <summary>The view lives in its own window (saved, <see cref="PanelWindowState"/>), whether that window is open or not.</summary>
    private bool IsDetached(PanelView view) => Config.IsDetached(WindowKey(view));

    private bool IsWindowOpen(PanelView view) => view switch
    {
        PanelView.Requests => Windows.IsOpen<SongRequestsWindow>(),
        PanelView.Music => Windows.IsOpen<MusicControlWindow>(),
        PanelView.Ensemble => Windows.IsOpen<EnsembleWindow>(),
        _ => Windows.IsOpen<TrackListWindow>(),
    };

    private bool IsInWindow(PanelView view) => IsDetached(view) || IsWindowOpen(view);

    /// <summary>Opens the view's window, which detaches the view (saved).</summary>
    private void OpenWindow(PanelView view)
    {
        switch (view)
        {
            case PanelView.Requests: Windows.Open<SongRequestsWindow>(); break;
            case PanelView.Music: Windows.Open<MusicControlWindow>(); break;
            case PanelView.Ensemble: Windows.Open<EnsembleWindow>(); break;
            default: Windows.Open<TrackListWindow>(); break;
        }
    }

    /// <summary>Returns the view to the main window (saved) and closes its window.</summary>
    private void DockBack(PanelView view)
    {
        Config.SetDetached(WindowKey(view), false);
        switch (view)
        {
            case PanelView.Requests: Windows.Close<SongRequestsWindow>(); break;
            case PanelView.Music: Windows.Close<MusicControlWindow>(); break;
            case PanelView.Ensemble: Windows.Close<EnsembleWindow>(); break;
            default: Windows.Close<TrackListWindow>(); break;
        }
    }

    /// <summary>The menu's own-window toggle: detach and open, or dock back.</summary>
    private void ToggleWindow(PanelView view)
    {
        if (IsInWindow(view))
            DockBack(view);
        else
            OpenWindow(view);
    }

    /// <summary>
    /// The area under the player: the current view, filling the rest of the window, or a pointer to its window
    /// while it is detached (show the window / dock back). The ensemble has a header line: the ensemble toolbar.
    /// </summary>
    private void DrawPanel()
    {
        var view = CurrentView;
        ImGui.Separator();

        if (IsInWindow(view))
        {
            var open = IsWindowOpen(view);
            ImUi.TextMuted(string.Format(open ? Language.main_panel_in_window : Language.main_panel_opens_in_window, ViewLabel(view)));
            if (!open)
            {
                if (ImGui.Button($"{Language.main_panel_show_window}##panelShowWindow"))
                    OpenWindow(view);
                ImGui.SameLine();
            }
            if (ImGui.Button($"{Language.main_panel_dock_back}##panelDockBack"))
                DockBack(view);
            return;
        }

        if (view == PanelView.Ensemble)
        {
            _trackList.DrawHeader(TrackListMode.Ensemble);
            ImGui.Separator();
        }

        using var child = ImRaii.Child("##mainPanelContent", new Vector2(-1, 0));
        if (!child) return;

        switch (view)
        {
            case PanelView.Music:
                DrawMusicControlPanel();
                break;
            case PanelView.Requests:
                Windows.Get<SongRequestsWindow>().DrawContent();
                break;
            default:
                _trackList.DrawRows(view == PanelView.Ensemble ? TrackListMode.Ensemble : TrackListMode.Solo, inline: true);
                break;
        }
    }

    /// <summary>
    /// The view button, at the end of the play row: shows the current view, and opens the menu that picks
    /// the view or opens one in its own window. Carries the request queue count while song requests are on.
    /// </summary>
    private void DrawPanelViewButton()
    {
        ImGui.SameLine();
        var view = CurrentView;
        var tooltip = string.Format(Language.main_panel_view_tooltip, ViewLabel(view));
        if (ImUi.IconButton(ViewIcon(view), "##panelView", tooltip, Config.themeColor, size: Style.Dimensions.ButtonLarge))
            ImGui.OpenPopup(PanelViewMenuId);

        var requests = SongRequestsOn ? _songRequests.Queue.Count : 0;
        if (requests > 0)
            ImUi.CornerBadge(requests.ToString(), ImUiTone.Info);

        DrawPanelViewMenu();
    }

    private void DrawPanelViewMenu()
    {
        using var popup = ImRaii.Popup(PanelViewMenuId);
        if (!popup) return;

        var iconColumn = ImGui.GetFontSize() * 1.6f;
        var labelWidth = 0f;
        foreach (var view in PanelViews)
        {
            if (IsAvailable(view))
                labelWidth = MathF.Max(labelWidth, ImGui.CalcTextSize(MenuLabel(view)).X);
        }

        var rowWidth = iconColumn + labelWidth + 12 * ImGuiHelpers.GlobalScale;
        foreach (var view in PanelViews)
        {
            if (IsAvailable(view))
                DrawPanelViewMenuRow(view, rowWidth, iconColumn);
        }
    }

    private string MenuLabel(PanelView view)
    {
        var label = ViewLabel(view);
        var requests = view == PanelView.Requests ? _songRequests.Queue.Count : 0;
        return requests > 0 ? $"{label} ({requests})" : label;
    }

    // One row of the view menu: the view (closes the menu) and, on the right, its own-window toggle.
    private void DrawPanelViewMenuRow(PanelView view, float rowWidth, float iconColumn)
    {
        using var id = ImRaii.PushId((int)view);
        var height = ImGui.GetFrameHeight();
        var rowMin = ImGui.GetCursorScreenPos();

        if (ImGui.Selectable("##panelViewPick", view == CurrentView, ImGuiSelectableFlags.None, new Vector2(rowWidth, height)))
        {
            SelectView(view);
            // a detached view opens in its own window, like MoP's detached pages
            if (IsDetached(view))
                OpenWindow(view);
        }

        ImGui.SameLine();
        var buttonPos = ImGui.GetCursorScreenPos();

        var textY = rowMin.Y + (height - ImGui.GetTextLineHeight()) * 0.5f;
        var padding = 4 * ImGuiHelpers.GlobalScale;
        ImGui.SetCursorScreenPos(new Vector2(rowMin.X + padding, textY));
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextUnformatted(ViewIcon(view).ToIconString());
        ImGui.SetCursorScreenPos(new Vector2(rowMin.X + padding + iconColumn, textY));
        ImGui.TextUnformatted(MenuLabel(view));

        ImGui.SetCursorScreenPos(buttonPos);
        var inWindow = IsInWindow(view);
        Vector4? color = inWindow ? Config.themeColor : null;
        var tooltip = inWindow ? Language.main_panel_dock_back_tooltip : Language.main_panel_open_in_window;
        if (ImUi.IconButton(FontAwesomeIcon.ExternalLinkAlt, "##panelViewPopOut", tooltip, color, size: new Vector2(height)))
        {
            ToggleWindow(view);
            ImGui.CloseCurrentPopup();
        }
    }
}
