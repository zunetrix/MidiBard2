using System.Collections.Generic;

namespace MidiBard;

/// <summary>A column of the song tables (playlist editor and song collection): visibility, header, cell and sort key.</summary>
internal enum SongColumn
{
    Name,
    Artist,
    Year,
    Duration,
    PlayCount,
    LastPlayed,
    Played,
    Rating,
    Tags,
    Comments,
    FilePath,
    FileModified,
    FileAddedAt,
    SongCreatedAt,
    IsValid,
}

/// <summary>Persisted column visibility of one song table.</summary>
internal interface ISongColumnSettings
{
    /// <summary>The columns this table can show, in display order.</summary>
    IReadOnlyList<SongColumn> Columns { get; }

    /// <summary>The visibility flag of <paramref name="column"/>, by reference so ImGui.Checkbox can edit it.</summary>
    ref bool Visible(SongColumn column);
}
