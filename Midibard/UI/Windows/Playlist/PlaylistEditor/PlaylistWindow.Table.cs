using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Playlist;
using MidiBard.Resources;
using MidiBard.Structs;

namespace MidiBard;

internal partial class PlaylistWindow
{
    private void DrawColumnsPopup()
    {
        if (SongTableColumns.DrawColumnsPopup("PlaylistColumnsPopup", Config.PlaylistWindowColumns))
            IpcProvider.SyncAllSettings();
    }

    private void DrawPlayedFilterButton()
    {
        var (icon, color, tooltip) = _filterPlayed switch
        {
            1 => (FontAwesomeIcon.Check, (Vector4?)Config.playedSongColor, Language.playlist_filter_played),
            2 => (FontAwesomeIcon.Times, (Vector4?)Style.Colors.Red, Language.playlist_filter_not_played),
            _ => (FontAwesomeIcon.Music, (Vector4?)null, Language.playlist_filter_all)
        };

        if (ImUi.IconButton(icon, "##filterPlayedBtn", tooltip, color))
        {
            _filterPlayed = (_filterPlayed + 1) % 3;
            SearchSongs();
        }
    }

    private void DrawSongList()
    {
        var columns = SongTableColumns.Visible(Config.PlaylistWindowColumns);

        // # and Actions are always visible
        using var table = ImRaii.Table("##SongTable", columns.Count + 2, SongTableColumns.TableFlags, new Vector2(-1, 0));
        if (!table) return;

        var frameH = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var fixedNoResize = ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize;
        ImGui.TableSetupColumn("#", fixedNoResize, ImGui.CalcTextSize("0000").X);
        ImGui.TableSetupColumn(Language.common_label_actions, fixedNoResize, frameH * 3 + spacing * 2);
        SongTableColumns.SetupColumns(columns);

        // Freeze 2 utility columns (#, actions) + 1 header row
        ImGui.TableSetupScrollFreeze(2, 1);

        // Combined label + filter row
        SongTableColumns.BeginHeaderRow();

        ImGui.TableNextColumn();
        ImGui.Text("#");

        ImGui.TableNextColumn();
        ImGui.Text(Language.common_label_actions);

        foreach (var column in columns)
        {
            ImGui.TableNextColumn();
            if (column == SongColumn.Played)
            {
                SongTableColumns.DrawHeaderBackground(column);
                DrawPlayedFilterButton();
                ImGui.SameLine();
                ImGui.Text(Language.common_label_played);
                continue;
            }

            switch (SongTableColumns.DrawHeader(column, _filter))
            {
                case SongTableColumns.HeaderChange.Sort: ApplySortPlaylistSongs(); break;
                case SongTableColumns.HeaderChange.Filter: SearchSongs(); break;
            }
        }

        SongTableColumns.DrawRows(_songSearchIndexes, PlaylistSongs.Count,
            (displayIndex, songIndex) => DrawSongEntry(displayIndex, PlaylistSongs[songIndex], songIndex, columns));
    }

    private void DrawSongEntry(int displayIndex, PlaylistSong ps, int songIndex, List<SongColumn> columns)
    {
        var song = ps.Song;
        if (song == null) return;

        ImGui.PushID($"##PlaylistSongEntry_{song.Id}");
        using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Red, !song.IsValid))
        {
            // Table row
            ImGui.TableNextRow();

            // # column - always visible
            ImGui.TableNextColumn();
            ImGui.Text($"{displayIndex + 1:0000}");
            ImGui.OpenPopupOnItemClick("##PLSongContextMenu", ImGuiPopupFlags.MouseButtonRight);

            // Actions column - always visible
            ImGui.TableNextColumn();
            if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, $"##RemoveSongBtn_{song.Id}"))
            {
                _ = DeleteSongAsync(song.Id);
            }

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Edit, $"##EditSongBtn_{song.Id}", Language.common_action_edit))
            {
                _selectedSongIndex = songIndex;
                _selectedSong = song;
                Windows.Get<SongEditWindow>().EditSong(song.Id, _selectedPlaylist.Id);
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(AgentPerformanceMetronome.IsEnsembleModeRunning || _session.IsRunning))
            {
                if (ImUi.IconButton(FontAwesomeIcon.Play, $"##LoadSongToPlaybackBtn_{song.Id}", Language.playlist_tooltip_load_playback))
                {
                    _selectedSongIndex = songIndex;
                    _selectedSong = song;
                    _ = PlaySongAsync();
                }
            }

            foreach (var column in columns)
            {
                ImGui.TableNextColumn();
                switch (column)
                {
                    case SongColumn.Name:
                        var isSelected = _selectedSongIndex == songIndex;
                        if (ImGui.Selectable($"{song.Name}##Song_{song.Id}", isSelected))
                        {
                            _selectedSongIndex = songIndex;
                            _selectedSong = song;
                        }
                        ImGui.OpenPopupOnItemClick("##PLSongContextMenu", ImGuiPopupFlags.MouseButtonRight);
                        ImUi.ToolTip(song.FilePath);

                        // DnD payload carries song.Id so reorder works correctly even when a
                        // column sort is active (display indices differ from DB order).
                        if (ImGui.BeginDragDropSource())
                        {
                            unsafe
                            {
                                int id = song.Id;
                                ImGui.SetDragDropPayload("DND_PL_SONG", new ReadOnlySpan<byte>(&id, sizeof(int)), ImGuiCond.None);
                            }
                            ImGui.Text($"({displayIndex + 1}) {song.Name}");
                            ImGui.EndDragDropSource();
                        }

                        using (ImRaii.PushColor(ImGuiCol.DragDropTarget, Style.Components.DragDropTarget))
                        {
                            if (ImGui.BeginDragDropTarget())
                            {
                                var payload = ImGui.AcceptDragDropPayload("DND_PL_SONG");
                                if (!payload.IsNull && payload.IsDelivery())
                                {
                                    unsafe
                                    {
                                        int fromSongId = *(int*)payload.Data;
                                        if (fromSongId != song.Id)
                                            _ = ReorderPlaylistSongByIdAsync(fromSongId, song.Id);
                                    }
                                }
                                ImGui.EndDragDropTarget();
                            }
                        }
                        break;
                    case SongColumn.Played:
                        if (ps.IsPlayed)
                        {
                            if (ImUi.IconButtonStyled(FontAwesomeIcon.Check, ImUiTone.Success, $"ToggleIsPlayed_{song.Id}", Language.playlist_tooltip_toggle_status))
                            {
                                _ = UpdatePlaylistSongPlayedStatusAsync(songIndex, false);
                            }
                        }
                        else
                        {
                            if (ImUi.IconButtonStyled(FontAwesomeIcon.Times, ImUiTone.Danger, $"ToggleIsPlayed_{song.Id}", Language.playlist_tooltip_toggle_status))
                            {
                                _ = UpdatePlaylistSongPlayedStatusAsync(songIndex, true);
                            }
                        }
                        break;
                    case SongColumn.FileAddedAt:
                        ImGui.Text(ps.AddedAt.ToString("g"));
                        break;
                    default:
                        SongTableColumns.DrawCell(column, song, Config.playedSongColor);
                        break;
                }
            }
        }
        DrawSongContextMenu(ps, song, songIndex);
        ImGui.PopID();
    }

    private void DrawSongContextMenu(PlaylistSong ps, Song song, int songIndex)
    {
        using var popup = ImUi.Popup("##PLSongContextMenu");
        if (!popup) return;

        var isCurrentPlaylist = _selectedPlaylist?.Id == _navigator.CurrentPlaylist?.Id;
        var isPlayed = ps.IsPlayed;

        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonInfoNormal)
            .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonInfoNormal)
            .Push(ImGuiCol.ButtonActive, Style.Components.ButtonInfoNormal))
        {
            ImGui.Button($"{song.Name ?? song.FilePath}", new Vector2(ImGui.GetContentRegionAvail().X, 0));
        }

        ImGui.Separator();

        if (ImGui.MenuItem(Language.playlist_menu_toggle_played))
            _ = UpdatePlaylistSongPlayedStatusAsync(songIndex, !isPlayed);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        using (ImRaii.Disabled(!isCurrentPlaylist))
        {
            if (ImGui.MenuItem(Language.playlist_menu_send_song_to_chat))
                PlaylistManager.SendSongToChat(songIndex);
        }

        if (ImGui.MenuItem(Language.playlist_menu_copy_song_name))
        {
            var songName = isCurrentPlaylist
                ? PlaylistManager.GetPostSongName(songIndex)
                : song.Name ?? string.Empty;
            ImGui.SetClipboardText(songName);
            DalamudApi.ShowNotification(Language.main_notify_song_name_copied, NotificationType.Info, 5000);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.MenuItem(Language.playlist_menu_edit_midi))
            Windows.Get<MidiEditorWindow>().OpenFromFile(song.FilePath);

        if (ImGui.MenuItem(Language.playlist_menu_edit_lyric))
        {
            Windows.Get<LyricsEditorWindow>().OpenForSong(song.FilePath);
            Windows.Open<LyricsEditorWindow>(focus: false);
        }

        if (ImGui.MenuItem(Language.common_action_open_in_explorer))
            WindowsApi.OpenFileLocation(song.FilePath);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.MenuItem(Language.playlist_menu_edit_data))
            Windows.Get<SongEditWindow>().EditSong(song.Id, _selectedPlaylist!.Id);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImUi.GuardMenuItem(Language.playlist_menu_remove_song))
        {
            _ = DeleteSongAsync(song.Id);
        }
    }
}
