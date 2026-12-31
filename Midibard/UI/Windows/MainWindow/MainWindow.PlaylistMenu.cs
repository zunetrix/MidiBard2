using System;
using System.Numerics;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Resources;

namespace MidiBard;

internal partial class MainWindow
{
    private void DrawPlaylistMenu()
    {
        if (_importHelper.IsImporting)
        {
            DrawImportProgress();
        }

        if (_navigator.CurrentPlaylist?.IsTemp == true)
        {
            ImUi.DrawColoredBanner("Temp Playlist (not saved)", Style.Colors.Orange);
        }

        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, ImGuiHelpers.ScaledVector2(4, 4)))
        {
            using (ImRaii.Disabled(_importHelper.IsRunning))
            {
                using (ImRaii.Group())
                {
                    if (ImUi.IconButton(FontAwesomeIcon.Plus, "##btnPlaylistImportFile", Language.main_btn_import_file, size: Style.Dimensions.ButtonLarge))
                        RunImportFileTask();

                    ImGui.SameLine();
                    if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##btnPlaylistImportFolder",
                            Language.main_btn_import_folder, size: Style.Dimensions.ButtonLarge))
                        RunImportFolderTask();
                }
            }

            //-------------------

            ImGui.SameLine();
            Vector4? color = Config.enableSearching ? Config.themeColor : null;
            if (ImUi.IconButton(FontAwesomeIcon.Search, "##PlaylistSearchBtn", Language.main_btn_search_playlist, color, size: Style.Dimensions.ButtonLarge))
            {
                Config.enableSearching ^= true;
            }

            //-------------------

            ImGui.SameLine();
            ImUi.IconButton(FontAwesomeIcon.TrashAlt, "##PlaylistClearPlaylistBtn", Language.main_btn_clear_playlist_double_click, size: Style.Dimensions.ButtonLarge);
            if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                PlaylistManager.Clear();
            }

            //-------------------

            // ImGui.SameLine();
            // var fontAwesomeIcon = Config.UseStandalonePlaylistWindow
            //     ? FontAwesomeIcon.Compress
            //     : FontAwesomeIcon.Expand;
            // if (ImUi.IconButton(fontAwesomeIcon, "##btnPlaylistStandalonePlaylist",
            //         Language.setting_interface_standalone_playlist, size: Style.Dimensions.ButtonLarge))
            // {
            //     Config.UseStandalonePlaylistWindow ^= true;
            // }

            //-------------------

            ImGui.SameLine();
            ImUi.IconButton(FontAwesomeIcon.Eraser, "##ResetPlaylistPlayedStatusBtn", Language.playlist_tooltip_reset_played, size: Style.Dimensions.ButtonLarge);
            if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                PlaylistManager.ResetAllSongsPlayedStatusSync();
                // reset filter
                Config.SearchFilterPlayedOption = FilterPlayedSongOptions.ShowAll;
            }

            //-------------------

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Music,
                "##ShowLibraryBtn",
                "Library: playlists and song collection",
                size: Style.Dimensions.ButtonLarge)
            )
            {
                Windows.Toggle<LibraryWindow>();
            }

            //-------------------

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.EllipsisH,
                "##PlaylistMoreContextMenuBtn",
                Language.main_btn_more_options,
                size: Style.Dimensions.ButtonLarge)
            )
            {
                ImGui.OpenPopup("PlaylistPopupMenu");
            }
        }

        DrawMoreMenu();

        if (Config.enableSearching)
        {
            DrawPlaylistSearchBar();

            var isPlaylistFilteredWithoutMatches = searchedPlaylistIndexs.Count == 0
                && (_navigator.CurrentPlaylist?.Songs?.Count ?? 0) > 0
                && Config.enableSearching
                && (!string.IsNullOrEmpty(PlaylistSearchString) || Config.SearchFilterPlayedOption != FilterPlayedSongOptions.ShowAll);

            if (isPlaylistFilteredWithoutMatches)
            {
                ImUi.DrawColoredBanner(Language.playlist_status_no_matches, Style.Colors.RedVivid);
            }
        }
    }

    private async Task ExitTempPlaylistAsync()
    {
        try
        {
            var savedId = await PlaylistManager.ExitTempPlaylistAsync();
            IpcProvider.SyncAllSettings();
            // Clients go back to the leader's saved playlist, not to whichever one they had before
            if (savedId > 0)
                IpcProvider.LoadPlaylist(savedId);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "Error leaving the temp playlist");
        }
    }

    private void DrawMoreMenu()
    {
        using var popUp = ImUi.Popup("PlaylistPopupMenu");
        if (!popUp) return;

        var tempMode = _navigator.CurrentPlaylist?.IsTemp == true;
        if (ImGui.Checkbox("Temporary Playlist Mode", ref tempMode))
        {
            if (tempMode)
            {
                // Switch to the temp playlist; the saved playlist is left as it is
                PlaylistManager.EnterTempPlaylist();
                IpcProvider.SyncAllSettings();

                // Push the whole temp playlist, even an empty one: clients replace theirs with it,
                // so songs they kept from before (or missed broadcasts) do not linger.
                PlaylistManager.BroadcastTempPlaylist();
            }
            else
            {
                _ = ExitTempPlaylistAsync();
            }
        }

        ImUi.ToolTip("Use Temporary Playlist Mode to try out songs without adding them to your song collection");

        ImGui.Separator();

        // Not announced yet: testers open it with /midibard bardsync (hidden from the command lists, see BardSyncCommands)
        // if (ImGui.MenuItem("Bard Sync"))
        // {
        //     Windows.Toggle<BardSyncWindow>();
        // }
        //
        // ImUi.ToolTip("Many clients play one song solo, in sync");

        if (ImGui.MenuItem("Live Perform"))
        {
            Windows.Toggle<LiveInputWindow>();
        }

        ImUi.ToolTip("Play a MIDI device live on one or several clients");

        ImGui.Separator();

        if (ImGui.MenuItem("Midi Editor"))
        {
            Windows.Toggle<MidiEditorWindow>();
        }

        if (ImGui.MenuItem("Lyrics Editor"))
        {
            Windows.Toggle<LyricsEditorWindow>();
        }

        ImGui.Separator();

        if (ImGui.MenuItem(Language.window_online_midi_browser))
        {
            Windows.Toggle<BardMusicLibraryWindow>();
        }
    }
}
