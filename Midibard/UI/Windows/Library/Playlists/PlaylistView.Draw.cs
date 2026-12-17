using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Extensions.Time;
using MidiBard.Resources;

namespace MidiBard;

internal partial class PlaylistView
{
    public void Draw()
    {
        if (_pendingPopup != null) { ImGui.OpenPopup(_pendingPopup); _pendingPopup = null; }
        DrawColumnsPopup();

        if (_selectedPlaylist != null)
            DrawRightPanel();
        else
            ImGui.Text("Select a playlist to view details");
    }

    public void DrawMenus() => DrawFileMenu();

    public void OpenColumnsPopup() => OpenPopup("PlaylistColumnsPopup");

    /// <summary>Song count (shown / total while filtered), played count and total duration, right-aligned on the title row.</summary>
    private void DrawSummaryChips()
    {
        var total = PlaylistSongs.Count;
        var shown = _songSearchIndexes.Count;
        var played = PlaylistSongs.Count(ps => ps.IsPlayed);

        LibraryChips.DrawRightAligned(
            new LibraryChip(shown == total ? $"{total}" : $"{shown} / {total}", FontAwesomeIcon.Music, ImUiTone.Info, Language.common_label_songs),
            new LibraryChip($"{played} / {total}", FontAwesomeIcon.Check, ImUiTone.Success, Language.common_label_played),
            new LibraryChip(_playlistTotalDuration.GetDurationString(), FontAwesomeIcon.Clock, ImUiTone.Default, Language.common_label_duration));
    }

    private void DrawFileMenu()
    {
        using var menu = ImRaii.Menu(Language.playlist_menu_file);
        if (!menu) return;

        ImUi.TextIcon(FontAwesomeIcon.FileImport);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.playlist_menu_import_rules))
            Windows.Toggle<ExtractionRulesWindow>();
        ImUi.ToolTip(Language.playlist_menu_import_rules_tooltip);

        ImUi.TextIcon(FontAwesomeIcon.FileExport);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.playlist_menu_export))
        {
            if (_selectedPlaylist != null)
                Windows.Get<ExportWindow>().OpenForPlaylist(_selectedPlaylist.Name, PlaylistSongs);
        }

        ImGui.Separator();

        ImUi.TextIcon(FontAwesomeIcon.FileImport);
        ImGui.SameLine();
        if (ImGui.Selectable(Language.playlist_menu_import_json))
            RunImportOldPlaylistTask();
    }
}
