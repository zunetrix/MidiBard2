using System;
using System.Linq;
using System.Threading.Tasks;

using MidiBard.Playlist;

namespace MidiBard;

internal partial class PlaylistWindow
{
    private bool HasActiveFiltersOrSort => _filter.IsActive || _filterPlayed != 0;

    private void ClearFiltersAndSort()
    {
        _filter.Clear();
        _filterPlayed = 0;
        ApplySortPlaylistSongs();
    }

    private bool MatchesSongFilters(PlaylistSong ps)
    {
        if (ps.Song is not { } song || !_filter.Matches(song))
            return false;

        return _filterPlayed switch
        {
            1 => ps.IsPlayed,
            2 => !ps.IsPlayed,
            _ => true,
        };
    }

    private void SearchSongs()
    {
        _songSearchIndexes.Clear();
        _songSearchIndexes.AddRange(
            PlaylistSongs
                .Select((ps, index) => new { ps, index })
                .Where(x => MatchesSongFilters(x.ps))
                .Select(x => x.index)
        );
    }

    private void SearchPlaylists()
    {
        _playlistSearchIndexes.Clear();

        if (string.IsNullOrWhiteSpace(_playlistSearch))
        {
            _playlistSearchIndexes.AddRange(Enumerable.Range(0, _playlists.Count));
            return;
        }

        _playlistSearchIndexes.AddRange(
            _playlists
                .Select((playlist, index) => new { playlist, index })
                .Where(x => x.playlist.Name.Contains(_playlistSearch, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.index)
        );
    }

    private void ApplySortPlaylistSongs()
    {
        if (_selectedPlaylist == null || _filter.Sort(_selectedPlaylist.Songs, ps => ps.Song, ps => ps.AddedAt) is not { } sorted)
        {
            SearchSongs();
            return;
        }

        _selectedPlaylist.Songs = sorted;
        SearchSongs();

        // Persist the new order to the DB and notify other clients
        if (!_selectedPlaylist.IsTemp)
        {
            var playlist = _selectedPlaylist;
            var isCurrentPlaylist = _navigator.CurrentPlaylist?.Id == playlist.Id;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _database.PlaylistService.UpdateAsync(playlist);

                    // Reload local CurrentPlaylist so the player's in-memory order matches DB
                    if (isCurrentPlaylist)
                        await PlaylistManager.ReloadAsync();

                    // Broadcast so secondary clients also reload
                    IpcProvider.LoadPlaylist(playlist.Id);
                }
                catch (Exception ex)
                {
                    DalamudApi.PluginLog.Error(ex, "[PlaylistWindow] Failed to persist playlist sort order");
                }
            });
        }
    }
}
