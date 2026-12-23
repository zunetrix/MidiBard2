using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Interface.ImGuiNotification;

using MidiBard.Control;
using MidiBard.Control.MidiControl;
using MidiBard.Control.SongFlow;
using MidiBard.Extensions.DryWetMidi;
using MidiBard.Ipc;
using MidiBard.PartySync;
using MidiBard.Playlist;
using MidiBard.Playlist.Helpers;
using MidiBard.RemoteControl;
using MidiBard.Resources;
using MidiBard.Structs;

namespace MidiBard;

internal enum PlaylistSongLoadResult
{
    Loaded,
    PlaylistNotFound,
    SongNotFound,
    PerformanceUnavailable,
    PlaybackBusy,
    LoadFailed,
}

internal class PlaylistManager
{
    private readonly Configuration _config;
    private readonly IpcProvider _ipc;
    private readonly IPartySync _partySync;
    private readonly PlaylistNavigator _navigator;
    private readonly CurrentSongController _currentSongController;
    private readonly PlaylistCrudHelper _crudHelper;
    private readonly PlaylistSongStateManager _stateManager;
    private readonly SongFileOperationHelper _fileHelper;
    private readonly PlaylistUiHelper _uiHelper;

    // Current playlist and song live in the navigator; this class loads and changes playlists.
    private Playlist.Playlist? CurrentPlaylist => _navigator.CurrentPlaylist;

    // The in-memory temp playlist, kept while switching back to a saved playlist this session.
    private Playlist.Playlist? _tempPlaylist;
    // The saved playlist to go back to when leaving the temp playlist.
    private int _savedPlaylistId;

    private readonly DatabaseAccessor _database;

    private readonly PlaybackSession _session;
    // Lazy: these call back into this class
    private readonly Lazy<SongLoader> _songLoader;
    private readonly Lazy<SongPlayer> _songPlayer;
    private readonly Lazy<SongFlowCoordinator> _songFlow;
    private readonly Lazy<SongRequestService> _songRequests;
    private readonly IPartyService _party;

    public PlaylistManager(
        Configuration config,
        IpcProvider ipc,
        IPartySync partySync,
        DatabaseAccessor database,
        PlaybackSession session,
        PlaylistNavigator navigator,
        Lazy<SongLoader> songLoader,
        Lazy<SongPlayer> songPlayer,
        Lazy<SongFlowCoordinator> songFlow,
        Lazy<SongRequestService> songRequests,
        IPartyService party)
    {
        _party = party;
        _config = config;
        _songRequests = songRequests;
        _ipc = ipc;
        _partySync = partySync;
        _database = database;
        _session = session;
        _navigator = navigator;
        _songLoader = songLoader;
        _songPlayer = songPlayer;
        _songFlow = songFlow;

        // Initialize helpers (composition pattern); they share the navigator's current song
        _currentSongController = navigator.SongController;

        _crudHelper = new PlaylistCrudHelper(
            _currentSongController,
            _database,
            OnPlaylistLoaded);

        _stateManager = new PlaylistSongStateManager(
            _currentSongController,
            _database,
            _ipc,
            BroadcastToIpc);

        _fileHelper = new SongFileOperationHelper(
            _currentSongController,
            _database,
            RemoveSongAsync);

        _uiHelper = new PlaylistUiHelper(
            _currentSongController,
            _database,
            _config,
            _session,
            _ipc,
            _songPlayer,
            async (index) => await LoadPlaybackPrivate(),
            song => _songRequests.Value.RequesterNameFor(song));

        DalamudApi.PluginLog.Debug("[PlaylistManager] All helpers initialized");

        // Load last used playlist
        _ = LoadStartupPlaylistAsync();
    }

    // ==================== Helper Callbacks ====================

    private void OnPlaylistLoaded(int playlistId)
    {
        _ipc.LoadPlaylist(playlistId);
    }

    private void BroadcastToIpc(Action ipcAction)
    {
        ipcAction?.Invoke();
    }

    /// <summary>
    /// Makes <paramref name="playlist"/> current. Temp mode always mirrors the current playlist,
    /// so imports and clears act on the playlist the user sees.
    /// </summary>
    private void SetCurrentPlaylist(Playlist.Playlist? playlist)
    {
        _navigator.SetPlaylist(playlist);
        _config.TempPlaylistMode = playlist?.IsTemp == true;
        if (playlist is { IsTemp: true })
            _tempPlaylist = playlist;
        else if (playlist is { Id: > 0 })
            _savedPlaylistId = playlist.Id;
    }

    private static Playlist.Playlist NewTempPlaylist() =>
        new() { Id = 0, Name = "Quick Load", IsTemp = true };

    /// <summary>
    /// Switches to the temp playlist (the one from earlier this session, or a new empty one).
    /// The saved playlist is left untouched and comes back with <see cref="ExitTempPlaylistAsync"/>.
    /// </summary>
    public void EnterTempPlaylist()
    {
        if (CurrentPlaylist?.IsTemp == true)
        {
            _config.TempPlaylistMode = true;
            return;
        }

        SetCurrentPlaylist(_tempPlaylist ?? NewTempPlaylist());
        _currentSongController.Clear();
    }

    /// <summary>
    /// Leaves the temp playlist and loads the saved playlist that was current before it.
    /// The temp playlist stays in memory for the rest of the session.
    /// Returns the saved playlist id now current, or 0 if none could be loaded.
    /// </summary>
    public async Task<int> ExitTempPlaylistAsync()
    {
        _config.TempPlaylistMode = false;
        if (CurrentPlaylist?.IsTemp != true)
            return CurrentPlaylist?.Id ?? 0;

        _currentSongController.Clear();
        if (_savedPlaylistId > 0)
            await LoadPlaylistByIdAsync(_savedPlaylistId);

        // The saved playlist is gone (deleted meanwhile): fall back to the first one
        if (CurrentPlaylist?.IsTemp == true)
            await LoadLastPlaylistAsync();

        return CurrentPlaylist is { IsTemp: false, Id: > 0 } saved ? saved.Id : 0;
    }

    /// <summary>
    /// Reload the current playlist from database
    /// </summary>
    public async Task ReloadAsync()
    {
        if (CurrentPlaylist != null && !CurrentPlaylist.IsTemp)
        {
            await LoadPlaylistByIdAsync(CurrentPlaylist.Id);
        }
    }

    /// <summary>Raised on the framework thread after <see cref="RefreshCurrentPlaylistSongsAsync"/> updated the current playlist's songs.</summary>
    public event Action? CurrentPlaylistSongsRefreshed;

    /// <summary>
    /// Re-reads the songs of the current (saved) playlist from the database and swaps them into the
    /// in-memory entries, so song edits made elsewhere (tags deleted/merged/renamed, metadata) show up
    /// in the player and the song request catalog. Order, played flags and the current song are kept.
    /// When the playlist itself changed elsewhere (songs deleted from the library, removed from or added to this
    /// playlist in the Library), the in-memory list would keep stale entries and write them back on its next save:
    /// the playlist is reloaded whole instead, here and on the IPC clients. The temp playlist is not in the database.
    /// The other clients only learn of writes made here through IPC: when <paramref name="songDataChanged"/> (songs or
    /// tags edited, e.g. a sync of the song collection) they reload the playlist too. A playlist-only change (order,
    /// played flags) has its own IPC messages and is not sent again.
    /// </summary>
    public async Task RefreshCurrentPlaylistSongsAsync(bool songDataChanged = true)
    {
        var current = CurrentPlaylist;
        if (current == null || current.IsTemp || current.Id <= 0)
            return;

        try
        {
            var fresh = await _database.PlaylistService.GetByIdAsync(current.Id);
            if (fresh == null)
                return;

            var songs = fresh.Songs
                .Where(ps => ps.Song is { Id: > 0 })
                .GroupBy(ps => ps.Song!.Id)
                .ToDictionary(g => g.Key, g => g.First().Song!);

            var reload = false;
            await DalamudApi.Framework.RunOnFrameworkThread(() =>
            {
                if (!ReferenceEquals(CurrentPlaylist, current))
                    return;

                if (!HasSameSongs(current, fresh))
                {
                    reload = true;
                    return;
                }

                foreach (var playlistSong in current.Songs)
                {
                    if (playlistSong.Song is { Id: > 0 } song && songs.TryGetValue(song.Id, out var updated))
                        playlistSong.Song = updated;
                }

                CurrentPlaylistSongsRefreshed?.Invoke();
            });

            if (reload)
            {
                await ReloadAsync();
                _ipc.LoadPlaylist(current.Id);
            }
            else if (songDataChanged && ReferenceEquals(CurrentPlaylist, current))
            {
                // a load on the other clients only reads the database: no write there, so no change comes back
                _ipc.LoadPlaylist(current.Id);
            }
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, $"[PlaylistManager] Error refreshing the songs of playlist {current.Id}");
        }
    }

    /// <summary>Same songs (and how many times each), in any order: a reorder or a played flag is not a change of songs.</summary>
    private static bool HasSameSongs(Playlist.Playlist a, Playlist.Playlist b) =>
        a.Songs.Count == b.Songs.Count &&
        a.Songs.Select(ps => ps.Song?.Id ?? 0).Order()
            .SequenceEqual(b.Songs.Select(ps => ps.Song?.Id ?? 0).Order());

    /// <summary>
    /// Load last used playlist from database
    /// </summary>
    private async Task LoadLastPlaylistAsync()
    {
        try
        {
            var playlist = await _crudHelper.LoadLastPlaylistAsync();
            // Null means DB init failed or no playlists exist - use an in-memory fallback
            // so CurrentPlaylist is never left null after startup.
            SetCurrentPlaylist(playlist ?? new Playlist.Playlist { Name = "Default" });
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, "Error loading last playlist");
            SetCurrentPlaylist(new Playlist.Playlist { Name = "Default" });
        }
    }

    /// <summary>
    /// Startup: loads the saved playlist, then enters an empty temp playlist if the plugin
    /// was closed in Temp mode (temp songs are not kept between sessions).
    /// </summary>
    private async Task LoadStartupPlaylistAsync()
    {
        var startInTempMode = _config.TempPlaylistMode;
        await LoadLastPlaylistAsync();
        if (startInTempMode)
            EnterTempPlaylist();
    }

    /// <summary>
    /// Load playlist by ID from database
    /// </summary>
    public async Task LoadPlaylistByIdAsync(int playlistId)
    {
        try
        {
            DalamudApi.PluginLog.Warning($"LoadPlaylistByIdAsync({playlistId})");
            var playlist = await _crudHelper.LoadPlaylistByIdAsync(playlistId);
            if (playlist != null)
            {
                SetCurrentPlaylist(playlist);
            }
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, $"Error loading playlist {playlistId}");
        }
    }

    /// <summary>
    /// Load an in-memory temporary playlist from file paths. Not persisted to DB.
    /// If a temp playlist is already active, appends the new songs to it.
    /// </summary>
    public async Task LoadTempPlaylistAsync(IEnumerable<string> filePaths, IProgress<(int current, int total)>? progress = null)
    {
        // Append to existing temp playlist, or create a fresh one
        var target = (CurrentPlaylist?.IsTemp == true)
            ? CurrentPlaylist
            : _tempPlaylist ?? NewTempPlaylist();

        var existingPaths = target.Songs
            .Where(ps => ps.Song != null)
            .Select(ps => ps.Song.FilePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newPaths = filePaths
            .Where(p => File.Exists(p) && existingPaths.Add(p))
            .ToList();

        if (newPaths.Count == 0)
        {
            if (!ReferenceEquals(CurrentPlaylist, target))
            {
                SetCurrentPlaylist(target);
                _currentSongController.Clear();
            }
            return;
        }

        progress?.Report((0, newPaths.Count));

        var newSongs = new List<PlaylistSong>(newPaths.Count);
        for (int i = 0; i < newPaths.Count; i++)
        {
            newSongs.Add(await CreateTempSongAsync(newPaths[i]));
            progress?.Report((i + 1, newPaths.Count));
        }

        target.Songs.AddRange(newSongs);

        if (!ReferenceEquals(CurrentPlaylist, target))
        {
            SetCurrentPlaylist(target);
            _currentSongController.Clear();
        }

        DalamudApi.PluginLog.Debug($"[PlaylistManager] Quick Load: +{newSongs.Count} songs (total {target.Songs.Count})");
    }

    private async Task<PlaylistSong> CreateTempSongAsync(string filePath)
    {
        var duration = await Task.Run(() =>
            _database.MidiFileService.LoadMidiFile(filePath)?.GetDurationTimeSpan() ?? TimeSpan.Zero);

        return new PlaylistSong
        {
            Song = new Song
            {
                FilePath = filePath,
                Name = Path.GetFileNameWithoutExtension(filePath),
                Duration = duration,
            },
            IsPlayed = false,
        };
    }

    private int _tempSyncVersion;

    /// <summary>
    /// IPC client: makes the temp playlist hold exactly <paramref name="filePaths"/>, in that order,
    /// and makes it current. Songs already in it are kept (played flags, current song); missing ones
    /// are loaded. Replacing instead of appending keeps clients in step with the leader after clears,
    /// removals and re-entering Temp mode.
    /// </summary>
    public async Task ReplaceTempPlaylistAsync(IEnumerable<string>? filePaths)
    {
        var version = ++_tempSyncVersion;
        var target = (CurrentPlaylist?.IsTemp == true)
            ? CurrentPlaylist
            : _tempPlaylist ?? NewTempPlaylist();

        var existing = new Dictionary<string, PlaylistSong>(StringComparer.OrdinalIgnoreCase);
        foreach (var ps in target.Songs)
        {
            if (ps.Song?.FilePath is { } path)
                existing.TryAdd(path, ps);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var songs = new List<PlaylistSong>();
        foreach (var path in filePaths ?? [])
        {
            if (string.IsNullOrEmpty(path) || !seen.Add(path))
                continue;
            if (existing.TryGetValue(path, out var kept))
                songs.Add(kept);
            else if (File.Exists(path))
                songs.Add(await CreateTempSongAsync(path));
        }

        // A newer list arrived while this one was loading: that one wins
        if (version != _tempSyncVersion)
            return;

        target.Songs.Clear();
        target.Songs.AddRange(songs);

        if (!ReferenceEquals(CurrentPlaylist, target))
        {
            SetCurrentPlaylist(target);
            _currentSongController.Clear();
        }
        else if (_currentSongController.CurrentPlayingSong is { } current && !songs.Contains(current))
        {
            _currentSongController.Clear();
        }

        DalamudApi.PluginLog.Debug($"[PlaylistManager] Temp playlist synced: {songs.Count} songs");
    }

    /// <summary>
    /// Leader: sends the whole temp playlist to the clients, which replace theirs with it
    /// (<see cref="ReplaceTempPlaylistAsync"/>). Does nothing outside Temp mode.
    /// </summary>
    public void BroadcastTempPlaylist()
    {
        if (CurrentPlaylist is not { IsTemp: true } temp)
            return;

        var filePaths = temp.Songs
            .Where(ps => ps.Song?.FilePath != null)
            .Select(ps => ps.Song!.FilePath)
            .ToArray();
        _ipc.LoadTempPlaylist(filePaths);
    }

    /// <summary>
    /// Switch to a different playlist
    /// </summary>
    public async Task SwitchToPlaylistAsync(int playlistId)
    {
        await LoadPlaylistByIdAsync(playlistId);
        _currentSongController.Clear();
        if (CurrentPlaylist != null)
            _ipc.LoadPlaylist(CurrentPlaylist.Id);
    }

    /// <summary>
    /// Get all playlists (for UI)
    /// </summary>
    public async Task<List<Playlist.Playlist>> GetAllPlaylistsAsync()
    {
        return await _database.PlaylistService.GetAllAsync();
    }

    /// <summary>
    /// Get all playlists with song details loaded.
    /// Used when callers need aggregate song metadata such as total duration.
    /// </summary>
    public async Task<List<Playlist.Playlist>> GetAllPlaylistsWithSongsAsync()
    {
        return await _database.PlaylistService.GetAllWithSongsAsync();
    }

    /// <summary>
    /// Get songs for a specific playlist (for UI)
    /// </summary>
    public async Task<List<Song>> GetPlaylistSongsAsync(int playlistId)
    {
        return await _uiHelper.GetPlaylistSongsAsync(playlistId);
    }

    /// <summary>
    /// Create a new playlist
    /// </summary>
    public async Task<Playlist.Playlist?> CreatePlaylistAsync(string name)
    {
        return await _database.PlaylistService.CreateAsync(name);
    }

    /// <summary>
    /// Delete a playlist
    /// </summary>
    public async Task DeletePlaylistAsync(int playlistId)
    {
        await _database.PlaylistService.DeleteAsync(playlistId);
    }

    /// <summary>
    /// Update playlist metadata (e.g. rename).
    /// </summary>
    public async Task<bool> UpdatePlaylistAsync(Playlist.Playlist playlist)
    {
        return await _database.PlaylistService.UpdateAsync(playlist);
    }

    /// <summary>
    /// Remove song from playlist
    /// </summary>
    public async Task RemoveSongFromPlaylistAsync(int playlistId, int songId)
    {
        await _database.PlaylistSongService.RemoveSongAsync(playlistId, songId);
    }

    /// <summary>
    /// Get playlist by ID
    /// </summary>
    public async Task<Playlist.Playlist?> GetPlaylistByIdAsync(int playlistId)
    {
        return await _uiHelper.GetPlaylistByIdAsync(playlistId);
    }

    /// <summary>
    /// Loads one song by stable playlist and song IDs.
    /// The requested playlist is not made current until the playlist and song have
    /// both been validated and performance playback is available.
    /// </summary>
    public async Task<PlaylistSongLoadResult> LoadPlaylistSongAsync(int playlistId, int songId)
    {
        if (!PlaybackControlAvailability.GetPlayerSnapshot().CanPerform)
            return PlaylistSongLoadResult.PerformanceUnavailable;

        if (AgentPerformanceMetronome.IsEnsembleModeRunning || _session.IsRunning)
            return PlaylistSongLoadResult.PlaybackBusy;

        var playlist = await GetPlaylistByIdAsync(playlistId);
        if (playlist == null)
            return PlaylistSongLoadResult.PlaylistNotFound;

        if (FindSongIndexById(playlist, songId) < 0)
            return PlaylistSongLoadResult.SongNotFound;

        await SwitchToPlaylistAsync(playlistId);
        if (CurrentPlaylist?.Id != playlistId)
            return PlaylistSongLoadResult.LoadFailed;

        var songIndex = FindSongIndexById(CurrentPlaylist, songId);
        if (songIndex < 0)
            return PlaylistSongLoadResult.SongNotFound;

        return await _songFlow.Value.LoadPlaylistSong(songIndex)
            ? PlaylistSongLoadResult.Loaded
            : PlaylistSongLoadResult.LoadFailed;
    }

    internal static int FindSongIndexById(Playlist.Playlist? playlist, int songId)
    {
        if (playlist == null || songId <= 0)
            return -1;

        return playlist.Songs.FindIndex(playlistSong => playlistSong.Song?.Id == songId);
    }

    /// <summary>
    /// Load a playlist as the current playlist (for UI button)
    /// </summary>
    public async Task<Playlist.Playlist?> LoadPlaylistToCurrentAsync(int playlistId)
    {
        try
        {
            var playlist = await _crudHelper.LoadPlaylistToCurrentAsync(playlistId);
            if (playlist != null)
            {
                SetCurrentPlaylist(playlist);
                if (!playlist.IsTemp)
                    _ipc.LoadPlaylist(playlist.Id);
            }
            return playlist;
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, $"Error loading playlist {playlistId} to current");
            return null;
        }
    }

    /// <summary>
    /// Clear all songs from a playlist
    /// </summary>
    public async Task ClearPlaylistAsync(int playlistId)
    {
        try
        {
            await _database.PlaylistService.ClearAsync(playlistId);

            // If this is the current playlist, reload it
            if (CurrentPlaylist?.Id == playlistId)
            {
                await LoadPlaylistByIdAsync(playlistId);
                _ipc.LoadPlaylist(playlistId);
            }
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, $"Error clearing playlist {playlistId}");
        }
    }

    // ==================== Compatibility Methods for Sync Calls ====================

    /// <summary>
    /// Compatibility method - calls async version
    /// </summary>
    public void RemoveSync(int songIndex)
    {
        _ = RemoveSongAsync(songIndex);
    }

    /// <summary>
    /// Compatibility method - calls async version
    /// </summary>
    public void MoveSongToIndexSync(int songIndex, int targetIndex)
    {
        _ = MoveSongToIndexAsync(songIndex, targetIndex);
    }

    /// <summary>
    /// Compatibility method - calls async version
    /// </summary>
    public void ChangeSongPlayedStatusSync(int songIndex, bool isFilePlayed, bool incrementPlayCount = false)
    {
        _ = ChangeSongPlayedStatusAsync(songIndex, isFilePlayed, incrementPlayCount);
    }

    /// <summary>
    /// Compatibility method - calls async version
    /// </summary>
    public void ResetAllSongsPlayedStatusSync()
    {
        _ = ResetAllSongsPlayedStatusAsync();
    }

    /// <summary>
    /// Compatibility method - load last playlist (was sync, now async)
    /// </summary>
    public void LoadLastPlaylist()
    {
        _ = ReloadAsync();
    }

    public void SortBy<TKey>(Func<PlaylistSong, TKey>? orderBy = null, bool descending = false) where TKey : IComparable
    {
        if (orderBy == null || CurrentPlaylist == null) return;
        if (CurrentPlaylist.Songs == null || CurrentPlaylist.Songs.Count == 0) return;

        if (CurrentPlaylist.IsTemp)
        {
            CurrentPlaylist.SortBy(ps => (IComparable)orderBy(ps), descending);
            return;
        }

        _ = _stateManager.SortByAsync(CurrentPlaylist, ps => (IComparable)orderBy(ps), descending);
    }

    public void Clear()
    {
        if (CurrentPlaylist?.IsTemp == true)
        {
            CurrentPlaylist.Songs.Clear();
            _currentSongController.Clear();
            BroadcastTempPlaylist();
            return;
        }

        // Saved playlist: clear it in the DB too, otherwise the next import or reload
        // (here or on IPC clients) brings the old songs back.
        if (CurrentPlaylist is { Id: > 0 } saved)
        {
            saved.Songs.Clear();
            _currentSongController.Clear();
            _ = ClearPlaylistAsync(saved.Id);
            return;
        }

        _stateManager.ClearLocal(CurrentPlaylist);
    }

    public async Task RemoveSongAsync(int songIndex)
    {
        if (CurrentPlaylist == null || !CurrentPlaylist.IsValid)
            return;

        if (!_navigator.IsValidSongIndex(songIndex))
            return;

        NotifyPlaylistOrderChanged();

        // Delegate to state manager (handles local > persist > broadcast)
        await _stateManager.RemoveSongAsync(CurrentPlaylist, songIndex, persistToDb: !(CurrentPlaylist?.IsTemp == true));
    }

    private DateTime _lastOrderNotice;

    /// <summary>
    /// Play on multiple devices loads songs by their number in the playlist: tells the party leader that the other
    /// devices need the same change (at most once a minute).
    /// </summary>
    private void NotifyPlaylistOrderChanged()
    {
        if (!_config.playOnMultipleDevices || !_party.Current.IsPartyLeader)
            return;

        var now = DateTime.UtcNow;
        if (now - _lastOrderNotice < TimeSpan.FromMinutes(1))
            return;

        _lastOrderNotice = now;
        DalamudApi.ShowNotification(Language.pmd_playlist_order_changed, NotificationType.Warning, 8000);
    }

    public Task RemoveSongLocal(int songIndex)
    {
        // IPC Handler: Local-only removal (NO DB persist)
        // Called by secondary clients receiving RemoveTrackIndex via IPC
        if (CurrentPlaylist == null)
            return Task.CompletedTask;

        // Capture the song being removed to check later if it was current (O(1) identity check)
        if (songIndex < 0 || songIndex >= CurrentPlaylist.Songs.Count)
            return Task.CompletedTask;

        PlaylistSong? removedSong = CurrentPlaylist.Songs[songIndex];

        if (!CurrentPlaylist.RemoveSongAt(songIndex))
            return Task.CompletedTask;

        // Adjust current song if needed
        // If removed song was current, update reference (O(1) identity comparison)
        if (_currentSongController.CurrentPlayingSong == removedSong)
        {
            // Current song was removed - move to next available
            var nextSong = songIndex < CurrentPlaylist.Songs.Count
                ? CurrentPlaylist.Songs[songIndex]
                : CurrentPlaylist.Songs.LastOrDefault();
            _currentSongController.CurrentPlayingSong = nextSong;
        }

        DalamudApi.PluginLog.Debug($"[PlaylistManager] Removed song locally (IPC update): index {songIndex}");
        return Task.CompletedTask;
    }


    public async Task MoveSongToIndexAsync(int songIndex, int targetIndex)
    {
        if (CurrentPlaylist == null || !CurrentPlaylist.IsValid)
            return;

        if (!_navigator.IsValidSongIndex(songIndex))
            return;

        if (songIndex == targetIndex)
            return;

        NotifyPlaylistOrderChanged();

        // Delegate to state manager (handles local > persist > broadcast)
        await _stateManager.MoveSongToIndexAsync(CurrentPlaylist, songIndex, targetIndex, persistToDb: !(CurrentPlaylist?.IsTemp == true));
    }

    /// <summary>
    /// Move a song by its Song.Id. Safe when the UI is displaying a sorted view because
    /// CurrentPlaylist.Songs is always kept in original DB order.
    /// </summary>
    public async Task MoveSongByIdAsync(int fromSongId, int toSongId)
    {
        if (CurrentPlaylist == null || !CurrentPlaylist.IsValid)
            return;

        var fromIndex = CurrentPlaylist.Songs.FindIndex(ps => ps.Song?.Id == fromSongId);
        var toIndex = CurrentPlaylist.Songs.FindIndex(ps => ps.Song?.Id == toSongId);

        if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex)
            return;

        await MoveSongToIndexAsync(fromIndex, toIndex);
    }

    public Task MoveSongToIndexLocal(int songIndex, int targetIndex)
    {
        // Called by secondary clients receiving MoveSongToIndex via IPC
        if (CurrentPlaylist == null)
            return Task.CompletedTask;

        // Clamp target index
        targetIndex = Math.Clamp(targetIndex, 0, CurrentPlaylist.Songs.Count - 1);

        // 1. Local modification only
        if (!CurrentPlaylist.MoveSongToIndex(songIndex, targetIndex))
            return Task.CompletedTask;

        // NOTE: With reference-based tracking, current song identity survives reordering
        // No need to adjust - song reference remains same, just index changes

        DalamudApi.PluginLog.Debug($"[PlaylistManager] Moved song locally (IPC update): from {songIndex} to {targetIndex}");
        return Task.CompletedTask;
    }

    public void SetCurrentSongAsPlayed()
    {
        if (_session.IsLoaded)
        {
            var progress = _session.Current.GetPlaybackProgress();
            var playedThresholdPercent = 0.85;
            if (progress >= playedThresholdPercent && _currentSongController.CurrentPlayingSong != null)
            {
                // Guard: prevent double-increment when Playback_Finished and Stop() race
                // (e.g. user stops during the gap after the song completes naturally)
                if (!_navigator.TryMarkCurrentSongPlayed()) return;

                int currentIndex = _navigator.CurrentSongIndex;
                if (currentIndex >= 0)
                {
                    var shouldPersist = ShouldPersistCurrentSongCompletion(currentIndex, progress);
                    if (shouldPersist)
                    {
                        _ = ChangeSongPlayedStatusAsync(currentIndex, true, incrementPlayCount: true);
                    }
                    else
                    {
                        _ = ChangeSongPlayedStatusLocal(currentIndex, true);
                    }
                }
            }
        }
    }

    private bool ShouldPersistCurrentSongCompletion(int songIndex, double progress)
    {
        var isInParty = _party.Current.IsInParty;
        var isPartyLeader = _party.Current.IsPartyLeader;
        var actualEnsembleModeRunning = AgentPerformanceMetronome.IsEnsembleModeRunning;
        var shouldPersist = PlaybackCompletionPersistencePolicy.ShouldPersist(
            isInParty,
            isPartyLeader,
            actualEnsembleModeRunning,
            _config.EnableEnsemblePlayMode,
            _config.playOnMultipleDevices);

        LogPlaybackCompletionDecision(
            songIndex,
            progress,
            actualEnsembleModeRunning,
            isInParty,
            isPartyLeader,
            shouldPersist);

        return shouldPersist;
    }

    private void LogPlaybackCompletionDecision(
        int songIndex,
        double progress,
        bool actualEnsembleModeRunning,
        bool isInParty,
        bool isPartyLeader,
        bool shouldPersist)
    {
        var song = _currentSongController.CurrentPlayingSong?.Song;
        var songId = song?.Id ?? 0;
        var songName = song?.Name ?? "<unknown>";
        DalamudApi.PluginLog.Information(
            $"[PlaylistManager] Completion decision: index={songIndex}, songId={songId}, song='{songName}', progress={progress:P1}, ensembleRunning={actualEnsembleModeRunning}, isInParty={isInParty}, isPartyLeader={isPartyLeader}, enableEnsemblePlayMode={_config.EnableEnsemblePlayMode}, playOnMultipleDevices={_config.playOnMultipleDevices}, action={(shouldPersist ? "persist" : "local-only")}");
    }

    /// <summary>
    /// Full update: modifies song in-memory, persists to DB, and broadcasts via IPC.
    /// </summary>
    public async Task ChangeSongPlayedStatusAsync(int songIndex, bool isFilePlayed, bool incrementPlayCount = false)
    {
        await _stateManager.ChangeSongPlayedStatusAsync(
            CurrentPlaylist, songIndex, isFilePlayed,
            persistToDb: !(CurrentPlaylist?.IsTemp == true),
            incrementPlayCount: incrementPlayCount);
    }

    /// <summary>
    /// Full update: resets all songs played status in-memory, persists to DB, and broadcasts via IPC.
    /// </summary>
    public async Task ResetAllSongsPlayedStatusAsync()
    {
        await _stateManager.ResetAllSongsPlayedStatusAsync(
            CurrentPlaylist,
            persistToDb: !(CurrentPlaylist?.IsTemp == true));
    }

    /// <summary>
    /// Sets the played flag of a song in any saved playlist (e.g. from the song edit window).
    /// When it is the current playlist, the in-memory entry changes too and other clients are notified
    /// (otherwise the player keeps the old flag); other playlists are only persisted.
    /// </summary>
    public async Task SetPlaylistSongPlayedAsync(int playlistId, int songId, bool isPlayed)
    {
        var current = CurrentPlaylist;
        if (current is { IsTemp: false } && current.Id == playlistId)
        {
            var index = current.Songs.FindIndex(ps => ps.Song?.Id == songId);
            if (index >= 0)
            {
                await ChangeSongPlayedStatusAsync(index, isPlayed);
                return;
            }
        }

        var playlist = await _database.PlaylistService.GetByIdAsync(playlistId);
        var songIndex = playlist?.Songs.FindIndex(ps => ps.Song?.Id == songId) ?? -1;
        if (songIndex >= 0)
            await _database.PlaylistSongService.SetSongPlayedStatusAsync(playlistId, songIndex, isPlayed);
    }

    /// <summary>
    /// IPC handler: update played status locally only - no DB persist, no broadcast.
    /// Called when a secondary client receives a ChangeSongPlayedStatus IPC message.
    /// </summary>
    public Task ChangeSongPlayedStatusLocal(int songIndex, bool isSongPlayed)
    {
        return _stateManager.ChangeSongPlayedStatusAsync(
            CurrentPlaylist, songIndex, isSongPlayed, persistToDb: false, broadcastToIpc: false);
    }

    /// <summary>
    /// IPC handler: reset all played statuses locally only - no DB persist, no broadcast.
    /// Called when a secondary client receives a ResetAllSongsPlayedStatus IPC message.
    /// </summary>
    public Task ResetAllSongsPlayedStatusLocal()
    {
        return _stateManager.ResetAllSongsPlayedStatusAsync(
            CurrentPlaylist, persistToDb: false, broadcastToIpc: false);
    }

    /// <summary>
    /// Sync song file data - validates file path and recalculates duration
    /// </summary>
    public async Task SyncSongFileDataAsync(Song song)
    {
        if (song == null) return;

        // Delegate to file helper (handles validation, metadata sync, and persistence)
        await _fileHelper.SyncSongFileDataAsync(song);
    }

    /// <summary>
    /// Computes updated file data for a song in-memory without persisting.
    /// Returns true if any field changed. Use with BulkUpdateAsync for batch saves.
    /// </summary>
    public Task<bool> ComputeSyncSongFileDataAsync(Song song)
    {
        return _fileHelper.ComputeSyncFileDataAsync(song, _config.UseSyncByFileId);
    }

    /// <summary>
    /// Computes updated file data with selectable metadata fields.
    /// Always updates: FilePath, Duration, FileLastModifiedAt.
    /// Optionally re-extracts metadata fields from filename using ExtractionRules.
    /// </summary>
    public Task<bool> ComputeSyncSongFileDataAsync(
        Song song,
        HashSet<ExtractionField>? syncFields,
        List<ExtractionRule>? extractionRules)
    {
        return _fileHelper.ComputeSyncFileDataAsync(song, _config.UseSyncByFileId, syncFields, extractionRules);
    }

    public async Task AddSongsAsync(IEnumerable<string> filePaths)
    {
        if (CurrentPlaylist == null || !CurrentPlaylist.IsValid)
        {
            DalamudApi.PluginLog.Warning("[PlaylistManager] Cannot add songs - current playlist is invalid");
            return;
        }

        if (CurrentPlaylist.IsTemp)
        {
            // Temp playlist: add songs directly in memory, no DB writes
            foreach (var filePath in filePaths)
            {
                if (!File.Exists(filePath)) continue;
                var song = new Song
                {
                    FilePath = filePath,
                    Name = Path.GetFileNameWithoutExtension(filePath),
                };
                CurrentPlaylist.Songs.Add(new PlaylistSong { Song = song });
            }
            return;
        }

        // Delegate to file helper (handles file validation, creation, DB persistence)
        await _fileHelper.AddSongsAsync(CurrentPlaylist, filePaths, _config.UseSyncByFileId);

        // Notify other clients after file helper completes
        _ipc.LoadPlaylist(CurrentPlaylist.Id);
    }

    public string GetCurrentSongName() => _uiHelper.GetPostSongName();

    /// <summary>
    /// Get the formatted name for a specific playlist song at given index.
    /// Used when you need formatting for a song other than the currently playing one.
    /// </summary>
    public string GetPostSongName(int songIndex) => _uiHelper.GetPostSongName(songIndex, CurrentPlaylist);

    public int FindSongIndex(string songName) => _uiHelper.FindSongIndex(songName, CurrentPlaylist);

    public void SendSongToChat(int songIndex) => _uiHelper.SendSongToChat(songIndex, CurrentPlaylist);

    public async Task<bool> LoadPlayback(int? index = null, bool startPlaying = false, bool sync = true)
    {
        int? playbackIndex = index;

        if (index is int songIndex)
        {
            _navigator.SelectSong(songIndex);
        }
        else if (_currentSongController.CurrentPlayingSong != null && CurrentPlaylist != null)
        {
            // Calculate index once instead of on-demand lookup in GetCurrentSongIndex
            playbackIndex = CurrentPlaylist.Songs.IndexOf(_currentSongController.CurrentPlayingSong);
        }

        if (sync && playbackIndex >= 0)
        {
            // Use pre-calculated index instead of calling GetCurrentSongIndex() (O(n) lookup)
            _partySync.LoadSong(playbackIndex.Value, CurrentPlaylist);
        }

        if (await LoadPlaybackPrivate())
        {
            if (startPlaying)
            {
                _songPlayer.Value.DoPlay();
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// IPC client: loads the song at <paramref name="songIndex"/> of the leader's saved playlist, switching to that
    /// playlist first when this client is on another one (0 = the leader's playlist has no id: use the current one).
    /// </summary>
    internal async Task LoadSyncedPlaybackAsync(int songIndex, int playlistId)
    {
        var version = ++_syncedLoadVersion;
        if (playlistId > 0 && !IsCurrentSavedPlaylist(playlistId))
        {
            await LoadPlaylistByIdAsync(playlistId);
            if (version != _syncedLoadVersion)
                return;

            if (!IsCurrentSavedPlaylist(playlistId))
            {
                DalamudApi.PluginLog.Warning($"[PlaylistManager] Cannot load the leader's song: playlist {playlistId} not loaded");
                return;
            }
        }

        _navigator.SelectSong(songIndex);
        await LoadPlayback(null, false, false);
    }

    private bool IsCurrentSavedPlaylist(int playlistId) =>
        CurrentPlaylist is { IsTemp: false } current && current.Id == playlistId;

    // The latest song load received from the leader; an older one still preparing gives up
    private int _syncedLoadVersion;

    /// <summary>
    /// IPC client: loads the song at <paramref name="songIndex"/> of the leader's temp playlist
    /// (<paramref name="filePaths"/>), then brings this client's temp playlist in step with it. The song goes first
    /// so a client opened late, which has none of the songs, is ready in time for the ensemble.
    /// </summary>
    internal async Task LoadSyncedTempPlaybackAsync(int songIndex, string[] filePaths)
    {
        if (songIndex < 0 || songIndex >= filePaths.Length)
            return;

        var version = ++_syncedLoadVersion;
        var listVersion = _tempSyncVersion;
        var filePath = filePaths[songIndex];

        EnterTempPlaylist();
        var song = FindSong(filePath);
        if (song == null)
        {
            if (!File.Exists(filePath))
            {
                DalamudApi.PluginLog.Warning($"[PlaylistManager] Cannot load the leader's song, file not found: {filePath}");
                return;
            }

            var created = await CreateTempSongAsync(filePath);
            if (version != _syncedLoadVersion)
                return;

            // the playlist may have been synced meanwhile
            EnterTempPlaylist();
            song = FindSong(filePath);
            if (song == null)
            {
                song = created;
                CurrentPlaylist!.Songs.Add(song);
            }
        }

        _currentSongController.CurrentPlayingSong = song;
        var load = LoadPlayback(null, false, false);

        // unless a newer list arrived
        if (listVersion == _tempSyncVersion)
            await ReplaceTempPlaylistAsync(filePaths);
        await load;

        PlaylistSong? FindSong(string path) => CurrentPlaylist?.Songs.FirstOrDefault(ps =>
            string.Equals(ps.Song?.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> LoadPlaybackPrivate()
    {
        try
        {
            // Use song identity reference instead of index
            if (_currentSongController.CurrentPlayingSong == null)
                return false;

            var song = _currentSongController.CurrentPlayingSong.Song;
            if (song == null) return false;

            // Reset played-mark guard so the new song can be marked played when it finishes
            _navigator.ResetPlayedMark();

            return await _songLoader.Value.LoadAsync(song.FilePath);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Warning(e.ToString());
            return false;
        }
    }
}
