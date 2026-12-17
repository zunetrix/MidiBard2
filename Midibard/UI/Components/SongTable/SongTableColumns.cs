using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Playlist;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// Shared drawing of the song table columns (playlist editor and song collection): setup, header with sort button and
/// filter, plain cells, the show/hide columns popup and the clipped row loop. Columns that depend on the row type
/// (name selectable, played, added at) stay with the window.
/// </summary>
internal static class SongTableColumns
{
    public const ImGuiTableFlags TableFlags =
        ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Reorderable |
        ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY;

    public enum HeaderChange { None, Filter, Sort }

    public static string Label(SongColumn column) => column switch
    {
        SongColumn.Name => Language.common_label_name,
        SongColumn.Artist => Language.common_label_artist,
        SongColumn.Year => Language.common_label_year,
        SongColumn.Duration => Language.common_label_duration,
        SongColumn.PlayCount => Language.common_label_play_count,
        SongColumn.LastPlayed => Language.playlist_col_last_played,
        SongColumn.Played => Language.common_label_played,
        SongColumn.Rating => Language.common_label_rating,
        SongColumn.Tags => Language.common_label_tags,
        SongColumn.Comments => Language.common_label_comments,
        SongColumn.FilePath => Language.common_label_file_path,
        SongColumn.FileModified => Language.playlist_col_file_modified,
        SongColumn.FileAddedAt => Language.playlist_col_file_added,
        SongColumn.SongCreatedAt => Language.playlist_col_song_created,
        SongColumn.IsValid => Language.songs_col_valid,
        _ => column.ToString(),
    };

    public static bool IsSortable(SongColumn column) =>
        column is not (SongColumn.Played or SongColumn.Tags or SongColumn.Comments or SongColumn.FilePath);

    public static List<SongColumn> Visible(ISongColumnSettings settings) =>
        settings.Columns.Where(c => settings.Visible(c)).ToList();

    public static void SetupColumns(IEnumerable<SongColumn> columns)
    {
        foreach (var column in columns)
        {
            var width = column switch
            {
                SongColumn.Name => 180f,
                SongColumn.Artist or SongColumn.Tags or SongColumn.Comments => 140f,
                SongColumn.FilePath => 250f,
                _ => 0f,
            };
            ImGui.TableSetupColumn(Label(column), ImGuiTableColumnFlags.WidthFixed, width);
        }
    }

    /// <summary>Starts the combined label + filter header row (call before the per-column headers).</summary>
    public static void BeginHeaderRow()
    {
        ImGui.TableNextRow();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.TableHeaderBg));
    }

    /// <summary>Header cell of a shared column: sort button, label and filter input (call after TableNextColumn).</summary>
    public static HeaderChange DrawHeader(SongColumn column, SongFilterState filter)
    {
        var change = HeaderChange.None;
        var label = Label(column);

        ImGui.TableHeader($"##SongColumn.{column}");
        ImGui.SameLine(0, 0);
        if (IsSortable(column))
        {
            if (DrawSortButton(label, column, filter))
                change = HeaderChange.Sort;
            ImGui.SameLine();
        }
        ImGui.Text(label);

        var filterChanged = column switch
        {
            SongColumn.Name => FilterInput(column, ref filter.Name, 100),
            SongColumn.Artist => FilterInput(column, ref filter.Artist, 100),
            SongColumn.Year => FilterInput(column, ref filter.Year, 10),
            SongColumn.Comments => FilterInput(column, ref filter.Comments, 200),
            SongColumn.FilePath => FilterInput(column, ref filter.FilePath, 200),
            SongColumn.Tags => TagFilterCombo.Draw($"##filter{column}", filter.AvailableTags, filter.Tags),
            _ => false,
        };
        return filterChanged && change == HeaderChange.None ? HeaderChange.Filter : change;
    }

    /// <summary>Header cell of a column the window draws itself: header background and its id (call after TableNextColumn).</summary>
    public static void DrawHeaderBackground(SongColumn column)
    {
        ImGui.TableHeader($"##SongColumn.{column}");
        ImGui.SameLine(0, 0);
    }

    private static bool DrawSortButton(string label, SongColumn column, SongFilterState filter)
    {
        var icon = filter.SortColumn == column
            ? (filter.SortAscending ? FontAwesomeIcon.SortAmountUp : FontAwesomeIcon.SortAmountDown)
            : FontAwesomeIcon.Sort;

        if (!ImUi.IconButton(icon, $"##sortCol_{column}", string.Format(Language.playlist_tooltip_sort_by, label)))
            return false;

        filter.ToggleSort(column);
        return true;
    }

    private static bool FilterInput(SongColumn column, ref string value, int maxLength)
    {
        ImGui.SetNextItemWidth(-1);
        return ImGui.InputTextWithHint($"##filter{column}", Language.common_input_hint_filter, ref value, maxLength);
    }

    /// <summary>
    /// Cell of a column that only shows song data (call after TableNextColumn). Name, Played and FileAddedAt depend on
    /// the row and are drawn by the window.
    /// </summary>
    public static void DrawCell(SongColumn column, Song song, Vector4 validColor)
    {
        switch (column)
        {
            case SongColumn.Artist:
                ImGui.Text(song.Artist ?? "-");
                break;
            case SongColumn.Year:
                ImGui.Text(song.ReleaseYear > 0 ? song.ReleaseYear.ToString() : "-");
                break;
            case SongColumn.Duration:
                ImGui.Text(song.Duration.ToString(@"mm\:ss"));
                break;
            case SongColumn.PlayCount:
                ImGui.Text(song.PlayCount.ToString());
                break;
            case SongColumn.LastPlayed:
                ImGui.Text(song.LastPlayedAt?.ToString("g") ?? "-");
                break;
            case SongColumn.Rating:
                ImGui.Text(song.Rating > 0 ? new string('★', song.Rating) : "-");
                break;
            case SongColumn.Tags:
                ImGui.Text(song.Tags.Count > 0 ? string.Join(", ", song.Tags.Select(t => t.Name)) : "-");
                break;
            case SongColumn.Comments:
                ImGui.Text(song.Comments ?? string.Empty);
                break;
            case SongColumn.FilePath:
                ImGui.Text(song.FilePath ?? string.Empty);
                break;
            case SongColumn.FileModified:
                ImGui.Text(song.FileLastModifiedAt.ToString("g"));
                break;
            case SongColumn.SongCreatedAt:
                ImGui.Text(song.CreatedAt.ToString("g"));
                break;
            case SongColumn.IsValid:
                var (icon, color) = song.IsValid
                    ? (FontAwesomeIcon.Check, validColor)
                    : (FontAwesomeIcon.Times, Style.Colors.Red);
                using (ImRaii.PushColor(ImGuiCol.Text, color))
                using (ImRaii.PushFont(UiBuilder.IconFont))
                    ImGui.Text(icon.ToIconString());
                break;
        }
    }

    /// <summary>Show/hide columns popup; returns true when a column was toggled (the caller syncs the settings).</summary>
    public static bool DrawColumnsPopup(string id, ISongColumnSettings settings)
    {
        using var popup = ImUi.Popup(id);
        if (!popup) return false;

        ImGui.Text(Language.playlist_col_popup_title);
        ImGui.Separator();
        var changed = false;
        foreach (var column in settings.Columns)
            changed |= ImGui.Checkbox(Label(column), ref settings.Visible(column));
        return changed;
    }

    /// <summary>Draws the visible rows with a list clipper: <paramref name="drawRow"/> gets (display index, row index).</summary>
    public static void DrawRows(IReadOnlyList<int> rowIndexes, int rowCount, Action<int, int> drawRow)
    {
        var clipper = new ImGuiListClipper();
        clipper.Begin(rowIndexes.Count);
        while (clipper.Step())
        {
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                if (i >= rowIndexes.Count) break;
                var rowIndex = rowIndexes[i];
                if (rowIndex >= rowCount) continue;
                drawRow(i, rowIndex);
            }
        }
        clipper.End();
    }
}
