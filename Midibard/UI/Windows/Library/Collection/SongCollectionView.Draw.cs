using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Extensions.Time;
using MidiBard.Resources;

namespace MidiBard;

internal partial class SongCollectionView
{
    public void Draw()
    {
        if (_pendingPopup != null) { ImGui.OpenPopup(_pendingPopup); _pendingPopup = null; }

        if (_isLoading)
            return;

        // Fixed header at top
        using (ImRaii.Group())
        {
            DrawHeader();
        }

        DrawSongTable();
    }

    public void DrawMenus()
    {
        DrawFileMenu();
        DrawBulkOperationsMenu();
    }

    public void OpenColumnsPopup() => OpenPopup("SongsColumnsPopup");

    private void DrawFileMenu()
    {
        using var menu = ImRaii.Menu(Language.playlist_menu_file);
        if (!menu) return;

        ImUi.TextIcon(FontAwesomeIcon.FileImport);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.playlist_menu_import_rules))
        {
            Windows.Toggle<ExtractionRulesWindow>();
        }
        ImUi.ToolTip(Language.playlist_menu_import_rules_tooltip);

        ImUi.TextIcon(FontAwesomeIcon.FileExport);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.playlist_menu_export))
        {
            Windows.Get<ExportWindow>().OpenForSongs(_songs);
        }

        ImUi.TextIcon(FontAwesomeIcon.Database);
        ImGui.SameLine();
        if (ImGui.Selectable("Backup"))
        {
            Windows.Toggle<BackupWindow>();
        }
    }

    private void DrawBulkOperationsMenu()
    {
        using var menu = ImRaii.Menu(Language.songs_menu_bulk_operations);
        if (!menu) return;

        // Sync by File ID toggle
        var useSyncById = Config.UseSyncByFileId;
        if (ImGui.Checkbox("##UseSyncByFileId", ref useSyncById))
        {
            Config.UseSyncByFileId = useSyncById;
            Config.Save();
        }
        ImGui.SameLine();
        ImGui.Text(Language.songs_bulk_sync_by_file_id);
        ImUi.ToolTip(Language.songs_bulk_sync_by_file_id_tooltip);

        ImGui.Separator();

        // Stamp IDs
        using (ImRaii.Disabled(!Config.UseSyncByFileId))
        {
            ImUi.TextIcon(FontAwesomeIcon.Stamp);
            ImGui.SameLine();
            if (ImGui.Selectable(Language.songs_bulk_stamp_ids))
                OpenPopup("StampIdsPopup");
            ImUi.ToolTip(Language.songs_bulk_stamp_ids_tooltip);
        }

        ImGui.Separator();

        ImUi.TextIcon(FontAwesomeIcon.ExchangeAlt);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.songs_bulk_replace_path))
        {
            Windows.Get<BulkReplaceWindow>().Open(_songs);
        }
        ImUi.ToolTip(Language.songs_bulk_replace_path_tooltip);

        ImUi.TextIcon(FontAwesomeIcon.Sync);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.songs_bulk_sync_all))
        {
            SyncSongsFileData();
        }
        ImUi.ToolTip(Language.songs_bulk_sync_all_tooltip);

        using (ImRaii.Disabled(_selectedSongIds.Count == 0))
        {
            ImUi.TextIcon(FontAwesomeIcon.Sync);
            ImGui.SameLine();
            if (ImGui.Selectable(Language.songs_bulk_sync_selected))
                SyncSelectedSongsFileData();
            ImUi.ToolTip(Language.songs_bulk_sync_selected_tooltip);

            ImUi.TextIcon(FontAwesomeIcon.Trash);
            ImGui.SameLine();
            if (ImGui.Selectable(Language.songs_bulk_delete_selected))
                OpenPopup("DeleteSelectedSongsPopup");
            ImUi.ToolTip(Language.songs_bulk_delete_selected_tooltip);
        }

        ImUi.TextIcon(FontAwesomeIcon.Trash);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.songs_bulk_delete_all))
        {
            OpenPopup("DeleteAllSongsPopup");
        }
    }

    private void DrawHeader()
    {
        _drawLeftPanelToggle();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.Text(Language.playlist_menu_song_collection);
        DrawSummaryChips();
        ImGui.Separator();

        DrawMenuButtons();

        ImGui.Spacing();
        ImGui.Separator();

        // Fixed search input at top
        if (ImUi.IconButtonStyled(FontAwesomeIcon.Sync, ImUiTone.Success, "##ReloadSongsBtn", Language.playlist_tooltip_reload_songs))
        {
            _ = LoadSongsAsync();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##SongsSearchInput", Language.common_label_search, ref _filter.Search, 200, ImGuiInputTextFlags.AutoSelectAll))
            Search();

        ImGui.Separator();
        ImGui.Spacing();
    }

    /// <summary>Song count (shown / total while filtered) and, with a selection, its size and duration, right-aligned on the title row.</summary>
    private void DrawSummaryChips()
    {
        var total = _songs.Count;
        var shown = _searchIndexes.Count;
        var songsChip = new LibraryChip(shown == total ? $"{total}" : $"{shown} / {total}", FontAwesomeIcon.Music, ImUiTone.Info, Language.common_label_songs);

        if (_selectedSongIds.Count == 0)
        {
            LibraryChips.DrawRightAligned(songsChip);
            return;
        }

        var duration = GetSelectedSongsDuration().GetDurationString();
        var selectionTooltip = string.Format(Language.songs_counter_format, _selectedSongIds.Count, total, duration);
        LibraryChips.DrawRightAligned(
            songsChip,
            new LibraryChip($"{_selectedSongIds.Count}", FontAwesomeIcon.CheckSquare, ImUiTone.Primary, selectionTooltip),
            new LibraryChip(duration, FontAwesomeIcon.Clock, ImUiTone.Primary, selectionTooltip));
    }

    private void DrawMenuButtons()
    {
        using (ImRaii.Group())
        {
            if (ImUi.IconButton(FontAwesomeIcon.Plus, "##SongsImportFilesBtn", Language.main_btn_import_file, size: Style.Dimensions.ButtonLarge))
            {
                RunImportFileTask();
            }

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##SongsImportFolderBtn", Language.main_btn_import_folder, size: Style.Dimensions.ButtonLarge))
            {
                RunImportFolderTask();
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(_selectedSongIds.Count == 0))
            {
                if (ImUi.IconButton(FontAwesomeIcon.FileCirclePlus, "##SongsAddSelectedToPlaylistBtn", Language.songs_btn_add_to_playlist, size: Style.Dimensions.ButtonLarge))
                {
                    _ = LoadPlaylistTargetsAsync();
                    OpenPopup("AddSelectedSongsToPlaylistPopup");
                }
            }
            ImUi.ToolTip(Language.songs_btn_add_to_playlist_tooltip);
            DrawAddSelectedSongsToPlaylistPopup();

            ImGui.SameLine();
            using (ImRaii.Disabled(_selectedSongIds.Count == 0))
            {
                if (ImUi.IconButton(FontAwesomeIcon.Tag, "##SongsBulkTagBtn", Language.songs_btn_tag_selected, size: Style.Dimensions.ButtonLarge))
                {
                    _ = LoadTagTargetsAsync();
                    ImGui.OpenPopup("BulkTagPopup");
                }
            }
            ImUi.ToolTip(Language.songs_btn_tag_selected_tooltip);
            DrawBulkTagPopup();

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.FileImport, "##SongsImportSettingsBtn", "Import Rules\nDefine rules to extract info from file name", size: Style.Dimensions.ButtonLarge))
            // {
            //     Windows.Toggle<ExtractionRulesWindow>();
            // }

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.Trash, "##SongsDeleteAllBtn", "Delete all Songs", size: Style.Dimensions.ButtonLarge))
            // {
            //     ImGui.OpenPopup("DeleteAllSongsPopup");
            // }
            DrawDeleteAllSongsPopup();
            DrawDeleteSelectedSongsPopup();

            ImGui.SameLine();
            using (ImRaii.Disabled(!HasActiveFiltersOrSort))
            {
                if (ImUi.IconButton(FontAwesomeIcon.FilterCircleXmark, "##SongsClearFiltersBtn", Language.songs_btn_clear_filters, size: Style.Dimensions.ButtonLarge))
                    ClearFiltersAndSort();
            }

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.Sync, "##SongsSyncFileDataBtn", "Sync MIDI Files: Checks all file paths and recalculates song durations and last modified dates (invalid songs are highlighted).", size: Style.Dimensions.ButtonLarge))
            // {
            //     SyncSongsFileData();
            // }

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.ExchangeAlt, "##SongsBulkReplacePathBtn", "Bulk Replace File Path Prefix\nUse this option if you move the songs folder", size: Style.Dimensions.ButtonLarge))
            //     Windows.Get<BulkReplaceWindow>().Open(_songs);

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.FileExport, "##SongsExportBtn", "Export", size: Style.Dimensions.ButtonLarge))
            // {
            //     Windows.Get<ExportWindow>().OpenForSongs(_songs);
            // }

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.Database, "##SongsBackupBtn", "Backup", size: Style.Dimensions.ButtonLarge))
            // {
            //     Windows.Toggle<BackupWindow>();
            // }

            // ImGui.SameLine();
            // if (ImUi.IconButton(FontAwesomeIcon.Tags, "#TagsWindowBtn", "Tags", size: Style.Dimensions.ButtonLarge))
            // {
            //     Windows.Toggle<TagsWindow>();
            // }
            DrawViewColumnsPopup();
            DrawStampIdsPopup();
            DrawSyncFileDataPopup();
        }
    }

    private void DrawViewColumnsPopup()
    {
        if (SongTableColumns.DrawColumnsPopup("SongsColumnsPopup", Config.SongsWindowColumns))
            IpcProvider.SyncAllSettings();
    }

    private async void RunImportFileTask()
    {
        _importHelper.OnImportCompleted = OnImportCompleted;
        await _importHelper.ShowAndImportFilesAsync();
    }

    private async void RunImportFolderTask()
    {
        _importHelper.OnImportCompleted = OnImportCompleted;
        await _importHelper.ShowAndImportFolderAsync();
    }
}
