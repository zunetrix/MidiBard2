using System;
using System.Collections.Generic;

namespace MidiBard;

/// <summary>
/// Persisted column visibility settings for the Songs collection window.
/// Fields must be public (not properties) to support ref passing to ImGui.Checkbox.
/// </summary>
public class SongsWindowColumnSettings : ISongColumnSettings
{
    public bool Name = true;
    public bool Artist = true;
    public bool Year = false;
    public bool Duration = true;
    public bool PlayCount = true;
    public bool LastPlayed = true;
    public bool Rating = true;
    public bool FilePath = false;
    public bool FileModified = true;
    public bool SongCreatedAt = false;
    public bool Tags = false;
    public bool Comments = false;
    public bool IsValid = false;

    private static readonly SongColumn[] DisplayOrder =
    [
        SongColumn.Name, SongColumn.Artist, SongColumn.Year, SongColumn.Duration, SongColumn.PlayCount,
        SongColumn.LastPlayed, SongColumn.Rating, SongColumn.FilePath, SongColumn.Tags, SongColumn.Comments,
        SongColumn.FileModified, SongColumn.SongCreatedAt, SongColumn.IsValid,
    ];

    IReadOnlyList<SongColumn> ISongColumnSettings.Columns => DisplayOrder;

    ref bool ISongColumnSettings.Visible(SongColumn column)
    {
        switch (column)
        {
            case SongColumn.Name: return ref Name;
            case SongColumn.Artist: return ref Artist;
            case SongColumn.Year: return ref Year;
            case SongColumn.Duration: return ref Duration;
            case SongColumn.PlayCount: return ref PlayCount;
            case SongColumn.LastPlayed: return ref LastPlayed;
            case SongColumn.Rating: return ref Rating;
            case SongColumn.FilePath: return ref FilePath;
            case SongColumn.FileModified: return ref FileModified;
            case SongColumn.SongCreatedAt: return ref SongCreatedAt;
            case SongColumn.Tags: return ref Tags;
            case SongColumn.Comments: return ref Comments;
            case SongColumn.IsValid: return ref IsValid;
            default: throw new ArgumentOutOfRangeException(nameof(column), column, "Not a column of the songs window");
        }
    }
}

/// <summary>
/// Persisted column visibility settings for the Playlist window song table.
/// Fields must be public (not properties) to support ref passing to ImGui.Checkbox.
/// </summary>
public class PlaylistWindowColumnSettings : ISongColumnSettings
{
    public bool Name = true;
    public bool Artist = true;
    public bool Year = false;
    public bool Duration = true;
    public bool PlayCount = true;
    public bool LastPlayed = true;
    public bool Played = true;
    public bool Rating = true;
    public bool Tags = false;
    public bool Comments = false;
    public bool FilePath = false;
    public bool FileModified = true;
    public bool FileAddedAt = false;
    public bool SongCreatedAt = false;

    private static readonly SongColumn[] DisplayOrder =
    [
        SongColumn.Name, SongColumn.Artist, SongColumn.Year, SongColumn.Duration, SongColumn.PlayCount,
        SongColumn.LastPlayed, SongColumn.Played, SongColumn.Rating, SongColumn.Tags, SongColumn.Comments,
        SongColumn.FilePath, SongColumn.FileModified, SongColumn.FileAddedAt, SongColumn.SongCreatedAt,
    ];

    IReadOnlyList<SongColumn> ISongColumnSettings.Columns => DisplayOrder;

    ref bool ISongColumnSettings.Visible(SongColumn column)
    {
        switch (column)
        {
            case SongColumn.Name: return ref Name;
            case SongColumn.Artist: return ref Artist;
            case SongColumn.Year: return ref Year;
            case SongColumn.Duration: return ref Duration;
            case SongColumn.PlayCount: return ref PlayCount;
            case SongColumn.LastPlayed: return ref LastPlayed;
            case SongColumn.Played: return ref Played;
            case SongColumn.Rating: return ref Rating;
            case SongColumn.Tags: return ref Tags;
            case SongColumn.Comments: return ref Comments;
            case SongColumn.FilePath: return ref FilePath;
            case SongColumn.FileModified: return ref FileModified;
            case SongColumn.FileAddedAt: return ref FileAddedAt;
            case SongColumn.SongCreatedAt: return ref SongCreatedAt;
            default: throw new ArgumentOutOfRangeException(nameof(column), column, "Not a column of the playlist window");
        }
    }
}
