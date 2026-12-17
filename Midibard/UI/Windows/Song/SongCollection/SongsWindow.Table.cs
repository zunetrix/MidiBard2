using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Playlist;
using MidiBard.Resources;

namespace MidiBard;

internal partial class SongsWindow
{
    private void DrawSongTable()
    {
        var columns = SongTableColumns.Visible(Config.SongsWindowColumns);

        // checkbox, # and Actions are always visible
        using var table = ImRaii.Table("##SongsTable", columns.Count + 3, SongTableColumns.TableFlags, new Vector2(-1, 0));
        if (!table) return;

        var frameH = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var fixedNoResize = ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize;
        ImGui.TableSetupColumn("##ColCheckbox", fixedNoResize, frameH);
        ImGui.TableSetupColumn("##ColNumber", fixedNoResize, ImGui.CalcTextSize("0000").X);
        ImGui.TableSetupColumn(Language.common_label_actions, fixedNoResize, frameH * 2 + spacing);
        SongTableColumns.SetupColumns(columns);

        // Freeze 3 utility columns (checkbox, #, actions) + 1 header row
        ImGui.TableSetupScrollFreeze(3, 1);

        // Combined label + filter row
        SongTableColumns.BeginHeaderRow();

        ImGui.TableNextColumn();
        ImGui.Text(""); // for checkbox show in 2nd line
        if (ImGui.Checkbox($"##GlobalMacroCheckbox", ref _isGlobalSongsCheckboxChecked))
        {
            if (_isGlobalSongsCheckboxChecked)
                SelectAllSongs();
            else
                ClearSongsSelection();
        }
        ImUi.ToolTip(Language.songs_tooltip_select_all);

        ImGui.TableNextColumn();
        ImGui.Text("#");

        ImGui.TableNextColumn();
        ImGui.Text(Language.common_label_actions);

        foreach (var column in columns)
        {
            ImGui.TableNextColumn();
            switch (SongTableColumns.DrawHeader(column, _filter))
            {
                case SongTableColumns.HeaderChange.Sort: ApplySortSongs(); break;
                case SongTableColumns.HeaderChange.Filter: Search(); break;
            }
        }

        SongTableColumns.DrawRows(_searchIndexes, _songs.Count,
            (displayIndex, songIndex) => DrawSongRow(displayIndex, _songs[songIndex], songIndex, columns));
    }

    private void DrawSongRow(int displayIndex, Song song, int songIndex, List<SongColumn> columns)
    {
        ImGui.PushID($"##SongEntry_{song.Id}");

        using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Red, !song.IsValid))
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            bool isChecked = _selectedSongIds.Contains(song.Id);
            if (ImGui.Checkbox($"##{song.Id}", ref isChecked))
            {
                if (isChecked)
                    _selectedSongIds.Add(song.Id);
                else
                    _selectedSongIds.Remove(song.Id);
            }

            // # column - always visible
            ImGui.TableNextColumn();
            ImGui.Text($"{displayIndex + 1:0000}");

            // Actions column - always visible
            ImGui.TableNextColumn();
            if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, $"##DeleteSongBtn_{songIndex}"))
            {
                _ = DeleteSongAsync(song.Id);
            }

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Edit, $"##EditSongBtn_{songIndex}", Language.common_action_edit))
            {
                Windows.Get<SongEditWindow>().EditSong(song.Id);
            }

            foreach (var column in columns)
            {
                ImGui.TableNextColumn();
                if (column == SongColumn.Name)
                {
                    ImGui.Selectable($"{song.Name}##Song_{song.Id}", false);
                    ImUi.ToolTip(song.FilePath);
                    ImGui.OpenPopupOnItemClick("##SWSongContextMenu", ImGuiPopupFlags.MouseButtonRight);
                }
                else
                {
                    SongTableColumns.DrawCell(column, song, Config.playedSongColor);
                }
            }
        }
        DrawSongContextMenu(song);
        ImGui.PopID();
    }

    private void DrawSongContextMenu(Song song)
    {
        using var popup = ImUi.Popup("##SWSongContextMenu");
        if (!popup) return;

        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonInfoNormal)
            .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonInfoNormal)
            .Push(ImGuiCol.ButtonActive, Style.Components.ButtonInfoNormal))
        {
            ImGui.Button(song.Name ?? song.FilePath, new Vector2(ImGui.GetContentRegionAvail().X, 0));
        }

        ImGui.Separator();

        if (ImGui.MenuItem(Language.playlist_menu_edit_midi))
            Windows.Get<MidiEditorWindow>().OpenFromFile(song.FilePath);

        if (ImGui.MenuItem(Language.playlist_menu_edit_lyric))
        {
            Windows.Get<LyricsEditorWindow>().OpenForSong(song.FilePath);
            Windows.Open<LyricsEditorWindow>(focus: false);
        }

        if (ImGui.MenuItem(Language.common_action_open_in_explorer))
            WindowsApi.OpenFileLocation(song.FilePath);
    }
}
