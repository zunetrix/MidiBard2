using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using MidiBard.Playlist;

namespace MidiBard.RemoteControl;

// Keeps the open requests if the game restarts: the queue is saved in the playlist database (one document
// per character) each time it changes, and restored on the next start. A restored queue with pending
// requests comes back on hold (in memory, apart from the performer's QueuePaused): the performer keeps it
// or starts a new one.
internal sealed partial class SongRequestService : IDisposable
{
    private readonly DatabaseAccessor _database;
    private readonly object _persistSync = new();

    // Content ID of the logged-in character, the key of its saved queue.
    private string? _stateKey;
    // The saved queue of _stateKey was read (or there was none); saving before that would overwrite it.
    private bool _stateLoaded;
    private long _savedRevision = -1;
    private int _saveScheduled;
    private volatile SongRequestRestoredResponse? _restored;
    private bool _disposed;

    /// <summary>
    /// A queue restored from the last session that waits for <see cref="KeepRestoredQueue"/> or
    /// <see cref="StartNewQueue"/>. While it waits, no request plays (see <see cref="IsQueueOnHold"/>).
    /// </summary>
    public SongRequestRestoredResponse? Restored => _restored;

    [AutoPostConstruct]
    private void Initialize()
    {
        ApplyQueueOptions();
        Queue.StateChanged += ScheduleSave;
        DalamudApi.ClientState.Login += OnLogin;
        // The database may open after this service: load when it reports itself ready.
        _database.Changed += OnDatabaseChanged;
        _ = DalamudApi.Framework.RunOnFrameworkThread(OnLogin);
    }

    /// <summary>Keeps the restored queue: it plays again, unless the performer paused the queue.</summary>
    public void KeepRestoredQueue()
    {
        if (_restored == null)
            return;

        _restored = null;
        Queue.NotifyChanged();
        TryAutoStart();
    }

    /// <summary>
    /// Starts a new queue: pending requests, votes, the current request and the song and requester
    /// cooldowns are dropped. Bans and settings stay (a paused queue stays paused). Ends the hold of a restored queue.
    /// </summary>
    public void StartNewQueue()
    {
        Queue.Reset();
        lock (_navigationSync)
        {
            _requestSong = null;
            _resumeAnchor = null;
        }

        if (_restored != null)
        {
            _restored = null;
            Queue.NotifyChanged();
        }

        DalamudApi.PluginLog.Information("[SongRequests] Started a new request queue.");
    }

    // Framework thread: login, plugin start.
    private void OnLogin()
    {
        var contentId = DalamudApi.PlayerState.ContentId;
        if (contentId == 0)
            return;

        var key = contentId.ToString(CultureInfo.InvariantCulture);
        _ = Task.Run(() => LoadState(key));
    }

    private void OnDatabaseChanged(LibraryChange change)
    {
        if (!_stateLoaded)
            OnLogin();
    }

    // Any thread, inside the queue lock: only schedules the save.
    private void ScheduleSave()
    {
        if (Interlocked.Exchange(ref _saveScheduled, 1) == 0)
            _ = Task.Run(SaveState);
    }

    private void SaveState()
    {
        // Cleared first: a change made while saving schedules another save.
        Interlocked.Exchange(ref _saveScheduled, 0);
        lock (_persistSync)
        {
            try
            {
                if (!_disposed)
                    SaveIfChanged();
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Warning(e, "[SongRequests] Could not save the request queue.");
            }
        }
    }

    // Under _persistSync.
    private void SaveIfChanged()
    {
        if (!_stateLoaded || _stateKey == null || _database.Current is not { } database)
            return;

        var revision = Queue.StateRevision;
        if (revision == _savedRevision)
            return;

        var document = SongRequestStateDocument.From(_stateKey, Queue.ExportState(), DateTime.UtcNow);
        database.Write(db => db.GetCollection<SongRequestStateDocument>(SongRequestStateDocument.CollectionName).Upsert(document));
        _savedRevision = revision;
    }

    private void LoadState(string key)
    {
        lock (_persistSync)
        {
            if (_disposed || (_stateLoaded && _stateKey == key))
                return;

            try
            {
                if (_database.Current is not { } database)
                    return; // OnDatabaseChanged retries once it opens

                // Another character logged in: save the queue in memory under its own key first.
                var switching = _stateLoaded && _stateKey != null;
                if (switching)
                    SaveIfChanged();

                var document = database.Read(db =>
                    db.GetCollection<SongRequestStateDocument>(SongRequestStateDocument.CollectionName).FindById(key));

                if (switching)
                {
                    Queue.Reset();
                    _restored = null;
                }

                _stateKey = key;
                _stateLoaded = true;

                if (document != null)
                    Restore(database, document);

                _savedRevision = Queue.StateRevision;
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Warning(e, "[SongRequests] Could not load the saved request queue.");
            }
        }
    }

    // Thread pool, under _persistSync. Songs come from the library: requests for deleted songs are dropped.
    private void Restore(LiteDbContext database, SongRequestStateDocument document)
    {
        var songs = database.SongRepository
            .GetSongsByIdsAsync(document.SongIds())
            .GetAwaiter()
            .GetResult()
            .Where(song => song is { Id: > 0, IsValid: true })
            .ToDictionary(song => song.Id, song =>
                new SongRequestSong(song.Id, DisplayName(song), song.Artist ?? string.Empty, DurationMs(song.Duration)));

        var state = document.ToState(songId => songs.GetValueOrDefault(songId));
        Queue.ImportState(state);

        var pending = state.Entries.Count;
        var dropped = document.Entries.Count - pending;
        DalamudApi.PluginLog.Information(
            $"[SongRequests] Restored the request queue saved {document.SavedAtUtc:u}: {pending} pending" +
            (dropped > 0 ? $", {dropped} dropped (song no longer in the library)." : "."));
        if (pending == 0)
            return;

        _restored = new SongRequestRestoredResponse(pending, document.SavedAtUtc.ToString("O"));
        Queue.NotifyChanged();
    }

    public void Dispose()
    {
        Queue.StateChanged -= ScheduleSave;
        DalamudApi.ClientState.Login -= OnLogin;
        _database.Changed -= OnDatabaseChanged;

        lock (_persistSync)
        {
            if (_disposed)
                return;

            try
            {
                SaveIfChanged();
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Warning(e, "[SongRequests] Could not save the request queue on unload.");
            }

            _disposed = true;
        }
    }
}
