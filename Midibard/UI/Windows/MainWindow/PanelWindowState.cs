using Dalamud.Interface;
using Dalamud.Interface.Windowing;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// Which views of the main window's panel live in their own window: a saved preference
/// (<see cref="Configuration.DetachedPages"/>, "MainWindow/viewId"), like MoP's detached pages.
/// Opening the view's window detaches it; closing the window keeps it detached (the panel shows a notice);
/// only "dock back" returns the view to the main window.
/// </summary>
internal static class PanelWindowState
{
    /// <summary>Tracks and Ensemble share the track list window.</summary>
    public const string TrackList = "MainWindow/TrackList";
    public const string Requests = "MainWindow/Requests";
    public const string Music = "MainWindow/Music";

    public static bool IsDetached(this Configuration config, string key) => config.DetachedPages.Contains(key);

    public static void SetDetached(this Configuration config, string key, bool detached)
    {
        if (detached == config.IsDetached(key))
            return;

        if (detached) config.DetachedPages.Add(key);
        else config.DetachedPages.Remove(key);
        config.Save();
    }

    /// <summary>Title bar button that docks the view back into the main window and closes its window.</summary>
    public static void AddDockBackButton(Window window, Configuration config, string key)
    {
        window.TitleBarButtons.Add(new TitleBarButton
        {
            AvailableClickthrough = false,
            Icon = FontAwesomeIcon.SignInAlt,
            ShowTooltip = () => ImUi.ToolTip(Language.main_panel_dock_back_tooltip),
            Click = _ =>
            {
                config.SetDetached(key, false);
                window.IsOpen = false;
            },
        });
    }
}
