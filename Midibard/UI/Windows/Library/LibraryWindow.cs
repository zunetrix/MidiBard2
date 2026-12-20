using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using MidiBard.Control.MidiControl;
using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// Playlists and the song collection in one window: the left panel lists the collection and the playlists, the right
/// panel shows the selected one (<see cref="PlaylistView"/> or <see cref="SongCollectionView"/>).
/// </summary>
internal sealed class LibraryWindow : ThemedWindow, IDisposable
{
    private readonly SongImportHelper _importHelper;
    private readonly MessageBanner _messageDisplay = new();
    private readonly WindowManager _windows;

    private readonly PlaylistView _playlists;
    private readonly SongCollectionView _collection;

    private LibraryMode _mode = LibraryMode.Playlists;
    private float _leftPanelWidth = 200f;
    private bool _showLeftPanel = true;

    private ILibraryView ActiveView => _mode == LibraryMode.Collection ? _collection : _playlists;

    // the id stays ###PlaylistWindow so the saved position and size of the old playlist editor carry over
    public LibraryWindow(Configuration config, IpcProvider ipcProvider, WindowManager windows, PlaylistManager playlistManager, DatabaseAccessor database, SongImportHelper importHelper, PlaybackSession session, EnsembleController ensemble, PlaylistNavigator navigator)
        : base($"{Plugin.Name} Library###PlaylistWindow")
    {
        _importHelper = importHelper;
        _windows = windows;
        _playlists = new PlaylistView(config, ipcProvider, windows, playlistManager, database, importHelper, session, ensemble, navigator,
            _messageDisplay, DrawLeftPanelToggle, () => IsOpen);
        _collection = new SongCollectionView(config, ipcProvider, windows, playlistManager, database, importHelper,
            _messageDisplay, DrawLeftPanelToggle, () => IsOpen && _mode == LibraryMode.Collection);

        Flags = ImGuiWindowFlags.MenuBar;
        Size = ImGuiHelpers.ScaledVector2(800, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(350, 300),
        };
    }

    /// <summary>Opens the window on <paramref name="mode"/>.</summary>
    public void Show(LibraryMode mode)
    {
        SetMode(mode);
        IsOpen = true;
    }

    /// <summary>Opens the song collection filtered to the songs tagged <paramref name="tagName"/>.</summary>
    public void ShowCollectionFilteredByTag(string tagName)
    {
        Show(LibraryMode.Collection);
        _collection.FilterByTag(tagName);
    }

    private void SetMode(LibraryMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        // a closed window activates the view in OnOpen
        if (IsOpen && mode == LibraryMode.Collection)
            _ = _collection.LoadSongsAsync();
    }

    public override void OnOpen()
    {
        base.OnOpen();
        // the left panel always lists the playlists
        _ = _playlists.LoadPlaylistsAsync();
        if (_mode == LibraryMode.Collection)
            _ = _collection.LoadSongsAsync();
    }

    public override void OnClose()
    {
        _playlists.ResetState();
        _collection.ResetState();
        base.OnClose();
    }

    public void Dispose()
    {
        _playlists.Dispose();
        _collection.Dispose();
    }

    public override void Draw()
    {
        DrawMenuBar();

        if (_importHelper.IsImporting)
            DrawImportProgress();

        _messageDisplay.Draw();

        if (_showLeftPanel)
        {
            var totalAvail = ImGui.GetContentRegionAvail().X;
            var minPanelPx = 120f * ImGuiHelpers.GlobalScale;
            var maxPanelPx = MathF.Max(minPanelPx, totalAvail - minPanelPx);
            _leftPanelWidth = MathF.Max(minPanelPx, MathF.Min(_leftPanelWidth, maxPanelPx));

            using (ImRaii.Child("##LibraryNavigation", ImGuiHelpers.ScaledVector2(_leftPanelWidth, -1), true))
                DrawLeftPanel();

            ImGui.SameLine();
            DrawSplitter(minPanelPx, maxPanelPx);
            ImGui.SameLine();
        }

        using (ImRaii.Child("##LibraryContent", ImGuiHelpers.ScaledVector2(-1, -1), true))
            ActiveView.Draw();
    }

    private void DrawMenuBar()
    {
        using (ImUi.PushPopupBorder())
        {
            using var menuBar = ImRaii.MenuBar();
            if (!menuBar) return;

            ActiveView.DrawMenus();

            if (ImGui.MenuItem(Language.playlist_menu_tags))
                _windows.Toggle<TagsWindow>();

            if (ImGui.MenuItem(Language.playlist_menu_import_rules))
                _windows.Toggle<ExtractionRulesWindow>();
            ImUi.ToolTip(Language.playlist_menu_import_rules_tooltip);

            if (ImGui.MenuItem(Language.playlist_menu_columns))
                ActiveView.OpenColumnsPopup();
        }
    }

    private void DrawLeftPanel()
    {
        if (DrawNavButton(FontAwesomeIcon.Music, Language.playlist_menu_song_collection, _mode == LibraryMode.Collection))
            SetMode(LibraryMode.Collection);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (_playlists.DrawNavigation(highlightSelected: _mode == LibraryMode.Playlists))
            SetMode(LibraryMode.Playlists);
    }

    /// <summary>
    /// Full-width, normal-height button with the icon and label aligned left (like the list rows below it);
    /// primary while <paramref name="active"/>.
    /// </summary>
    private static bool DrawNavButton(FontAwesomeIcon icon, string label, bool active)
    {
        var pos = ImGui.GetCursorScreenPos();
        var padding = ImGui.GetStyle().FramePadding;

        bool clicked;
        using (ImUi.PushToneButtonColors(active ? ImUiTone.Primary : ImUiTone.Default))
            clicked = ImGui.Button($"##LibraryNav_{label}", new Vector2(ImGui.GetContentRegionAvail().X, 0));

        var drawList = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.Text);
        var iconSize = ImUi.CalcIconSize(icon);
        ImUi.DrawIcon(drawList, icon, pos + new Vector2(padding.X, (ImGui.GetFrameHeight() - iconSize.Y) * 0.5f), color);
        drawList.AddText(pos + new Vector2(padding.X + iconSize.X + ImUi.IconGap, padding.Y), color, label);
        return clicked;
    }

    private void DrawLeftPanelToggle()
    {
        if (ImUi.IconButton(FontAwesomeIcon.Bars, "##ShowLeftPanelBtn", Language.playlist_tooltip_toggle_panel))
            _showLeftPanel = !_showLeftPanel;
    }

    private void DrawSplitter(float minWidth, float maxWidth)
    {
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0, 0)))
        {
            ImGui.InvisibleButton("##LibrarySplitter", ImGuiHelpers.ScaledVector2(5, -1));
            if (ImGui.IsItemHovered())
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);

            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                _leftPanelWidth = MathF.Max(minWidth, MathF.Min(_leftPanelWidth + ImGui.GetIO().MouseDelta.X, maxWidth));
        }
    }

    private void DrawImportProgress()
    {
        ZuneCommon.Ui.ImUi.ProgressBarLabeled(_importHelper.GetProgressValue(), _importHelper.GetProgressText(), Style.Colors.GrassGreen);

        if (ImUi.ButtonStyled(Language.common_action_cancel, ImUiTone.Danger))
            _importHelper.Cancel();
    }
}
