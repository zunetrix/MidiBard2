using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Resources;

namespace MidiBard;

internal partial class PlaylistView
{
    /// <summary>
    /// The playlists part of the window's left panel: new playlist, search and the list.
    /// Returns true when a playlist was clicked.
    /// </summary>
    public bool DrawNavigation(bool highlightSelected)
    {
        var clicked = false;
        // fixed header
        using (ImRaii.Group())
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Plus, ImUiTone.Primary, "##NewPlaylistBtn", Language.playlist_new_name))
            {
                ImGui.OpenPopup("##NewPlaylistPopup");
            }

            // Search playlists
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##PlaylistSearchInput", Language.common_label_search, ref _playlistSearch, 150, ImGuiInputTextFlags.AutoSelectAll))
            {
                SearchPlaylists();
            }
            DrawNewPlaylistPopup();
        }
        ImGui.Separator();

        ImGui.Text(Language.playlist_label_playlists);
        ImGui.Spacing();

        // Draw playlist list using indexes
        ImGui.BeginChild("##PlaylistScrolableArea");
        for (var i = 0; i < _playlistSearchIndexes.Count; i++)
        {
            var idx = _playlistSearchIndexes[i];
            var playlist = _playlists[idx];
            if (ImGui.Selectable($"{playlist.Name}##Song_{playlist.Id}", highlightSelected && _selectedPlaylist?.Id == playlist.Id))
            {
                clicked = true;
                _selectedPlaylist = playlist;
                _ = LoadPlaylistSongsAsync(playlist.Id);
            }
        }
        ImGui.EndChild();
        return clicked;
    }

    private void DrawRightPanel()
    {
        // Fixed header at top
        using (ImRaii.Group())
        {
            DrawRightPanelHeader();
        }

        // Scrollable content area with songs table
        DrawRightPanelContent();

        // Popups must be outside BeginChild to work properly
        DrawClearPlaylistPopup();
        DrawEditPlaylistPopup();
    }

    private void DrawRightPanelHeader()
    {
        _drawLeftPanelToggle();

        ImGui.SameLine();
        if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, "##DeletePlaylistBtn", tooltip: Language.playlist_delete))
        {
            DeleteSelectedPlaylistAsync();
        }

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Edit, "##EditPlaylistBtn", Language.playlist_tooltip_edit_name))
        {
            if (_selectedPlaylist != null)
            {
                _editPlaylistName = _selectedPlaylist.Name ?? string.Empty;
                ImGui.OpenPopup("##EditPlaylistPopup");
            }
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.Text($"{Language.playlist_label_playlist_prefix}{_selectedPlaylist?.Name}");
        DrawSummaryChips();
        ImGui.Separator();

        // Import buttons + column visibility button
        DrawMenuButtons();

        ImGui.Spacing();
        ImGui.Separator();

        // Search for songs
        if (ImUi.IconButtonStyled(FontAwesomeIcon.Sync, ImUiTone.Success, "##ReloadPlaylistSongsBtn", Language.playlist_tooltip_reload_songs))
        {
            if (_selectedPlaylist != null)
                _ = LoadPlaylistSongsAsync(_selectedPlaylist.Id);
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##PlaylistSearchSongInput", Language.common_label_search, ref _filter.Search, 250, ImGuiInputTextFlags.AutoSelectAll))
            SearchSongs();

        ImGui.Separator();
        ImGui.Spacing();
        // ImGuiHelpers.ScaledDummy(0, 5);
    }

    private void DrawRightPanelContent()
    {
        if (_isLoading)
        {
            // ImUi.DrawColoredBanner("Loading...", Style.Colors.Violet);
            return;
        }
        DrawSongList();
    }
}
