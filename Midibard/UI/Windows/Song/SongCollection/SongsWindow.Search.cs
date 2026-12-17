using System;
using System.Linq;

using MidiBard.Playlist;

namespace MidiBard;

internal partial class SongsWindow
{
    private bool HasActiveFiltersOrSort => _filter.IsActive;

    /// <summary>Filters the list to the songs tagged <paramref name="tagName"/> (the tags column filter).</summary>
    public void FilterByTag(string tagName)
    {
        _filter.Tags.Clear();
        if (!string.IsNullOrEmpty(tagName)) _filter.Tags.Add(tagName);
        Search();
    }

    private void ClearFiltersAndSort()
    {
        _filter.Clear();
        ApplySortSongs();
    }

    private void Search()
    {
        _searchIndexes.Clear();
        _searchIndexes.AddRange(
            _songs
                .Select((song, index) => new { song, index })
                .Where(x => _filter.Matches(x.song))
                .Select(x => x.index)
        );
        _isGlobalSongsCheckboxChecked = _searchIndexes.Count > 0
            && _searchIndexes.All(i => _selectedSongIds.Contains(_songs[i].Id));
    }

    private void ApplySortSongs()
    {
        if (_filter.Sort(_songs, s => s) is { } sorted)
            _songs = sorted;
        Search();
    }
}
