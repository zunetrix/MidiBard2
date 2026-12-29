using System;
using System.Collections.Generic;
using System.Threading.Tasks;

using MidiBard.Ipc;
using MidiBard.Playlist;

namespace MidiBard;

/// <summary>Song collection mode of the <see cref="LibraryWindow"/>: every song in the library, with bulk actions.</summary>
internal partial class SongCollectionView : ILibraryView, IDisposable
{
    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    private WindowManager Windows { get; }
    private PlaylistManager PlaylistManager { get; }

    // UI State
    private List<Song> _songs = new();

    // Search
    private readonly List<int> _searchIndexes = new();
    public HashSet<int> _selectedSongIds = new();
    private bool _isGlobalSongsCheckboxChecked = false;

    // Search box, per-column filters and sort of the song table
    private readonly SongFilterState _filter = new() { SearchIncludesFilePath = true };

    // Add selected songs to playlist
    private readonly List<Playlist.Playlist> _playlistTargets = new();
    private int _selectedPlaylistTargetIndex = 0;
    private bool _isLoadingPlaylistTargets = false;
    private bool _closeAddToPlaylistPopup = false;

    // Bulk tag selected songs
    private readonly List<Tag> _tagTargets = new();
    private string _selectedTagTargetName = string.Empty;
    private bool _isLoadingTagTargets = false;
    private bool _closeBulkTagPopup = false;
    private bool _bulkTagAdd = true;

    // Deferred popup opens (set inside menu items, flushed at the start of Draw, in the right panel)
    private string? _pendingPopup;
    private void OpenPopup(string id) => _pendingPopup = id;

    private bool _isLoading;

    // Import progress
    private readonly SongImportHelper _importHelper;

    // Components (owned by the window)
    private readonly MessageBanner _messageDisplay;
    private readonly Action _drawLeftPanelToggle;
    private readonly Func<bool> _isVisible;

    // Sync File Data popup - optional metadata fields (based on ExtractionField)
    private bool _syncFieldSongName = true;
    private bool _syncFieldArtist = true;
    private bool _syncFieldReleaseYear = true;
    private bool _syncFieldRating = false;
    private bool _syncFieldComments = false;
    private bool _syncFieldTags = false;
    private bool _syncForSelectedOnly = false;

    private readonly DatabaseAccessor _database;
    private readonly CoalescingReload _libraryReload;

    public SongCollectionView(Configuration config, IpcProvider ipcProvider, WindowManager windows, PlaylistManager playlistManager, DatabaseAccessor database, SongImportHelper importHelper,
        MessageBanner messageDisplay, Action drawLeftPanelToggle, Func<bool> isVisible)
    {
        _database = database;
        _libraryReload = new CoalescingReload(() => LoadSongsAsync(showLoading: false), nameof(SongCollectionView));
        _database.Changed += OnLibraryChanged;
        Config = config;
        IpcProvider = ipcProvider;
        Windows = windows;
        PlaylistManager = playlistManager;
        _importHelper = importHelper;
        _messageDisplay = messageDisplay;
        _drawLeftPanelToggle = drawLeftPanelToggle;
        _isVisible = isVisible;
    }

    private async Task OnImportCompleted()
    {
        await LoadSongsAsync();
    }

    private void OnSyncCompleted()
    {
        _ = LoadSongsAsync();
    }

    /// <summary>
    /// The view is shown: loads the songs. When they were loaded before, that list stays on screen and is
    /// refreshed in the background (changes made while the view was hidden).
    /// </summary>
    public void Activate()
    {
        if (_songs.Count > 0)
            _libraryReload.Request();
        else
            _ = LoadSongsAsync();
    }

    /// <summary>The window closed. The songs are kept, so it opens again without waiting for the database.</summary>
    public void ResetState()
    {
        _filter.Search = string.Empty;
        Search();
    }

    /// <param name="showLoading">False for background reloads (library changes): the table stays on screen until the new data is in.</param>
    public async Task LoadSongsAsync(bool showLoading = true)
    {
        if (showLoading) _isLoading = true;
        try
        {
            _songs = await _database.SongRepository.GetAllSongsWithTagsAsync();
            _filter.SetAvailableTags(_songs);
            Search();
        }
        finally
        {
            if (showLoading) _isLoading = false;
        }
    }

    public void Dispose() => _database.Changed -= OnLibraryChanged;

    /// <summary>Songs or tags changed anywhere (or the database was reopened): reload what the window shows.</summary>
    private void OnLibraryChanged(LibraryChange change)
    {
        // hidden: the next switch to the collection reloads it
        if (_isVisible() && (change & (LibraryChange.Songs | LibraryChange.Tags)) != 0)
            _libraryReload.Request();
    }
}
