using System;
using System.Collections.Generic;
using System.Linq;

using MidiBard.Playlist;

namespace MidiBard;

/// <summary>
/// Search box, per-column filters and sort of a song table. Fields are public so ImGui inputs can edit them by ref.
/// Holds no rows: the table owns its list and asks <see cref="Matches"/> and <see cref="Sort{T}"/>.
/// </summary>
internal sealed class SongFilterState
{
    public string Search = string.Empty;
    public string Name = string.Empty;
    public string Artist = string.Empty;
    public string Year = string.Empty;
    public string FilePath = string.Empty;
    public string Comments = string.Empty;
    public readonly HashSet<string> Tags = TagFilterCombo.NewFilter();

    public SongColumn? SortColumn;
    public bool SortAscending = true;

    /// <summary>Tag names present in the table's songs, offered by the tags filter.</summary>
    public IReadOnlyList<string> AvailableTags { get; private set; } = [];

    /// <summary>Whether the search box also matches the file path (it always matches name and artist).</summary>
    public bool SearchIncludesFilePath { get; init; }

    public bool IsActive =>
        SortColumn != null ||
        !string.IsNullOrEmpty(Search) ||
        !string.IsNullOrEmpty(Name) ||
        !string.IsNullOrEmpty(Artist) ||
        !string.IsNullOrEmpty(Year) ||
        !string.IsNullOrEmpty(FilePath) ||
        !string.IsNullOrEmpty(Comments) ||
        Tags.Count > 0;

    public void Clear()
    {
        Search = string.Empty;
        Name = string.Empty;
        Artist = string.Empty;
        Year = string.Empty;
        FilePath = string.Empty;
        Comments = string.Empty;
        Tags.Clear();
        SortColumn = null;
        SortAscending = true;
    }

    /// <summary>Clicking a column's sort button: sorts by it ascending, or flips the direction when it already sorts.</summary>
    public void ToggleSort(SongColumn column)
    {
        if (SortColumn == column)
        {
            SortAscending = !SortAscending;
        }
        else
        {
            SortColumn = column;
            SortAscending = true;
        }
    }

    public void SetAvailableTags(IEnumerable<Song?> songs) =>
        AvailableTags = songs
            .SelectMany(s => s?.Tags ?? Enumerable.Empty<Tag>())
            .Select(t => t.Name ?? "")
            .Where(n => !string.IsNullOrEmpty(n))
            .Distinct()
            .OrderBy(n => n)
            .ToList();

    public bool Matches(Song song)
    {
        if (!string.IsNullOrWhiteSpace(Search) &&
            !Contains(song.Name, Search) &&
            !Contains(song.Artist, Search) &&
            !(SearchIncludesFilePath && Contains(song.FilePath, Search)))
            return false;

        if (!string.IsNullOrWhiteSpace(Name) && !Contains(song.Name, Name))
            return false;

        if (!string.IsNullOrWhiteSpace(Artist) && !Contains(song.Artist, Artist))
            return false;

        if (!string.IsNullOrWhiteSpace(Year) && !Contains(song.ReleaseYear > 0 ? song.ReleaseYear.ToString() : "", Year))
            return false;

        if (!string.IsNullOrWhiteSpace(FilePath) && !Contains(song.FilePath, FilePath))
            return false;

        if (!string.IsNullOrWhiteSpace(Comments) && !Contains(song.Comments, Comments))
            return false;

        return TagFilterCombo.Matches(song, Tags);
    }

    /// <summary>
    /// <paramref name="rows"/> ordered by the sort column, or null when no column sorts.
    /// <paramref name="addedAt"/> gives the date a row was added (playlist rows); without it that column sorts by song id.
    /// </summary>
    public List<T>? Sort<T>(IEnumerable<T> rows, Func<T, Song?> song, Func<T, DateTime>? addedAt = null)
    {
        if (SortColumn is not { } column) return null;

        Func<T, object?> key = column switch
        {
            SongColumn.Name => r => song(r)?.Name,
            SongColumn.Artist => r => song(r)?.Artist,
            SongColumn.Year => r => song(r)?.ReleaseYear,
            SongColumn.Duration => r => song(r)?.Duration,
            SongColumn.PlayCount => r => song(r)?.PlayCount,
            SongColumn.LastPlayed => r => song(r)?.LastPlayedAt,
            SongColumn.Rating => r => song(r)?.Rating,
            SongColumn.FileModified => r => song(r)?.FileLastModifiedAt,
            SongColumn.FileAddedAt when addedAt != null => r => addedAt(r),
            SongColumn.SongCreatedAt => r => song(r)?.CreatedAt,
            SongColumn.IsValid => r => song(r)?.IsValid,
            _ => r => song(r)?.Id,
        };

        return (SortAscending ? rows.OrderBy(key) : rows.OrderByDescending(key)).ToList();
    }

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false;
}
