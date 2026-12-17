namespace MidiBard;

/// <summary>What the right side of the <see cref="LibraryWindow"/> shows.</summary>
internal enum LibraryMode
{
    Playlists,
    Collection,
}

/// <summary>
/// One mode of the <see cref="LibraryWindow"/>: its own menus and the right panel.
/// Popups the view opens from its menus are deferred and opened inside <see cref="Draw"/>, so OpenPopup and
/// BeginPopup run in the same ImGui window (the right panel child).
/// </summary>
internal interface ILibraryView
{
    /// <summary>The view's menus, drawn inside the window menu bar.</summary>
    void DrawMenus();

    /// <summary>Opens the show/hide columns popup of the view's song table.</summary>
    void OpenColumnsPopup();

    /// <summary>The right panel, drawn inside a child window.</summary>
    void Draw();
}
