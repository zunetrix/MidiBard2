using System;
using System.IO;

using Dalamud.Plugin;
using Dalamud.Plugin.Services;

using MidiBard.Playlist;
using MidiBard.Playlist.Helpers;
using MidiBard.Playlist.Services;

using ZuneCommon.Hosting;

namespace MidiBard;

/// <summary>
/// Owns the playlist database: opens it, closes it (e.g. while a backup is restored) and reopens it,
/// and exposes the repositories and playlist services built on it.
/// </summary>
/// <remarks>
/// The repositories and services are replaced on every open, so read them when they are used
/// instead of keeping them in a field. They are null while the database is closed.
/// <see cref="Changed"/> is the one place views learn that the library changed: every repository write
/// and every reopen end up there, batched and on the framework thread.
/// </remarks>
public sealed class DatabaseAccessor : IFrameworkTickable
{
    private readonly Configuration _config;
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IPluginLog _log;
    private readonly LibraryChangeTracker _changes = new();

    public DatabaseAccessor(Configuration config, IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        _config = config;
        _pluginInterface = pluginInterface;
        _log = log;
    }

    /// <summary>The open database, or null when it is closed or failed to open.</summary>
    public LiteDbContext? Current { get; private set; }

    public bool IsAvailable => Current != null;

    // Repositories
    public ISongRepository SongRepository { get; private set; } = null!;
    public IPlaylistRepository PlaylistRepository { get; private set; } = null!;
    public ITagRepository TagRepository { get; private set; } = null!;

    // Services
    public ISongService SongService { get; private set; } = null!;
    public IPlaylistService PlaylistService { get; private set; } = null!;
    public IPlaylistSongService PlaylistSongService { get; private set; } = null!;
    public IMidiFileService MidiFileService { get; private set; } = null!;
    public ITagService TagService { get; private set; } = null!;
    public IPlaylistExportService PlaylistExportService { get; private set; } = null!;

    /// <summary>
    /// Raised on the framework thread when the library changed: after repository writes (batched, see
    /// <see cref="LibraryChangeTracker"/>) and with <see cref="LibraryChange.All"/> after <see cref="Reopen"/>.
    /// Open views reload what they show; the current playlist takes the new song data.
    /// </summary>
    public event Action<LibraryChange>? Changed;

    /// <summary>Reports a change made outside the repositories (any thread); it is delivered with the next batch.</summary>
    public void NotifyChanged(LibraryChange change) => _changes.Add(change, LibraryChangeTracker.NowMs);

    public void Tick(IFramework framework)
    {
        var due = _changes.TakeDue(LibraryChangeTracker.NowMs);
        if (due == LibraryChange.None) return;

        // one failing view must not keep the others stale
        foreach (var handler in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<LibraryChange>)handler)(due);
            }
            catch (Exception ex)
            {
                _log.Error(ex, $"[Database] Error in a library change handler ({due})");
            }
        }
    }

    /// <summary>
    /// Opens the database and builds the playlist services. On failure the playlist features stay
    /// unavailable and the error is logged; the plugin keeps running.
    /// </summary>
    public void Open()
    {
        var dbPath = Path.Combine(_config.defaultPlaylistFolder ?? _pluginInterface.GetPluginConfigDirectory(), "midibard.db");
        var useWineLock = Dalamud.Utility.Util.IsWine();
        ClearServices();

        LiteDbContext? database = null;
        try
        {
            database = DatabaseInitializationRetryPolicy.Execute(
                () => new LiteDbContext(dbPath, useWineLock),
                retryEnabled: useWineLock,
                timeout: TimeSpan.FromSeconds(30),
                onRetry: (exception, attempt, delay) =>
                    _log.Warning(
                        exception,
                        $"[Database] Initialization attempt {attempt} failed; retrying in {delay.TotalMilliseconds:0} ms"));

            // Services first: IsAvailable turns true only once they exist
            BuildServices(database);
            database.Written += NotifyChanged;
            Current = database;
            _log.Information("Database services initialized successfully");
        }
        catch (Exception ex)
        {
            database?.Dispose();
            Current = null;
            ClearServices();
            _log.Error(ex, "Failed to initialize database - playlist features unavailable");
        }
    }

    public void Close()
    {
        if (Current != null) Current.Written -= NotifyChanged;
        Current?.Dispose();
        Current = null;
        ClearServices();
        _log.Information("[Database] Connection closed.");
    }

    public void Reopen()
    {
        Close();
        Open();
        NotifyChanged(LibraryChange.All);
        _log.Information("[Database] Connection reopened.");
    }

    private void BuildServices(LiteDbContext database)
    {
        SongRepository = database.SongRepository;
        PlaylistRepository = database.PlaylistRepository;
        TagRepository = database.TagRepository;

        MidiFileService = new MidiFileService(_config);
        SongService = new SongService(SongRepository, PlaylistRepository, MidiFileService);
        TagService = new TagService(TagRepository, SongRepository);
        PlaylistService = new PlaylistService(PlaylistRepository);
        PlaylistSongService = new PlaylistSongService(PlaylistRepository, SongRepository);
        PlaylistExportService = new PlaylistExportService();
    }

    private void ClearServices()
    {
        SongRepository = null!;
        PlaylistRepository = null!;
        TagRepository = null!;
        SongService = null!;
        PlaylistService = null!;
        PlaylistSongService = null!;
        MidiFileService = null!;
        TagService = null!;
        PlaylistExportService = null!;
    }
}
