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
    /// What the area under the player shows, in button order. Each view can also live in its own window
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

    private static readonly PanelView[] PanelViews = Enum.GetValues<PanelView>();

    private PanelView _panelView = PanelView.Tracks;

    // the button of the shown view was clicked again: nothing under the player
    private bool _panelHidden;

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
        _panelHidden = false;
        SelectTrackMode(view);
    }

    private static void SelectTrackMode(PanelView view)
    {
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

    /// <summary>The view is on screen, in its window or here. A pointer to a closed window does not count.</summary>
    private bool IsShowing(PanelView view) => IsInWindow(view) ? IsWindowOpen(view) : !_panelHidden && view == CurrentView;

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

    /// <summary>Closes the view's window; the view stays detached.</summary>
    private void CloseWindow(PanelView view)
    {
        switch (view)
        {
            case PanelView.Requests: Windows.Close<SongRequestsWindow>(); break;
            case PanelView.Music: Windows.Close<MusicControlWindow>(); break;
            case PanelView.Ensemble: Windows.Close<EnsembleWindow>(); break;
            default: Windows.Close<TrackListWindow>(); break;
        }
    }

    /// <summary>Returns the view to the main window (saved) and closes its window.</summary>
    private void DockBack(PanelView view)
    {
        Config.SetDetached(WindowKey(view), false);
        CloseWindow(view);
        // docked into a hidden panel it would just disappear
        if (_panelHidden)
            SelectView(view);
    }

    /// <summary>The click of a view's button: show the view where it lives, or hide it when it is showing.</summary>
    private void ToggleView(PanelView view)
    {
        var showing = IsShowing(view);
        if (!IsInWindow(view))
        {
            if (showing) _panelHidden = true;
            else SelectView(view);
        }
        else if (showing)
        {
            CloseWindow(view);
        }
        else
        {
            // the panel here keeps its view
            SelectTrackMode(view);
            OpenWindow(view);
        }
    }

    /// <summary>The right click of a view's button: detach and open, or dock back.</summary>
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
        if (_panelHidden) return;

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
    /// One button per view, after the play buttons, or in a line of their own when the window is too narrow. A click shows
    /// or hides the view, here or in its window; a right click opens it in its own window or docks it back.
    /// </summary>
    private void DrawPanelViewButtons()
    {
        var size = Style.Dimensions.ButtonLarge;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < PanelViews.Length * size.X + (PanelViews.Length - 1) * spacing)
            ImGui.NewLine();

        for (var i = 0; i < PanelViews.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            DrawPanelViewButton(PanelViews[i], size);
        }
    }

    /// <summary>
    /// Highlighted while the view shows, here or in its window. Always there: the ensemble's is dimmed for who does not lead
    /// a party. The requests' carries the queue count.
    /// </summary>
    private void DrawPanelViewButton(PanelView view, Vector2 size)
    {
        var available = IsAvailable(view);
        Vector4? color = available && IsShowing(view) ? Config.themeColor : null;
        var tooltip = available
            ? string.Format(Language.main_panel_button_tooltip, ViewLabel(view), IsInWindow(view) ? Language.main_panel_dock_back_tooltip : Language.main_panel_open_in_window)
            : $"{ViewLabel(view)}\n{Language.main_ensemble_leader_only}";

        using (ImRaii.Disabled(!available))
        {
            if (ImUi.IconButton(ViewIcon(view), $"##panelView{view}", tooltip, color, size: size))
                ToggleView(view);

            if (available && ImGui.IsItemClicked(ImGuiMouseButton.Right))
                ToggleWindow(view);
        }

        var requests = view == PanelView.Requests && SongRequestsOn ? _songRequests.Queue.Count : 0;
        if (requests > 0)
            ImUi.CornerBadge(requests.ToString(), ImUiTone.Info);
    }
}
