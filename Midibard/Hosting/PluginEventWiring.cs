using System.Threading;
using System.Threading.Tasks;

using MidiBard.Control.SongFlow;
using MidiBard.LiveInput;
using MidiBard.Managers;
using MidiBard.Playlist;
using MidiBard.RemoteControl;

namespace MidiBard.Hosting;

/// <summary>
/// Connects service events whose publisher and listener don't know each other:
/// the ensemble start and end (EnsembleManager), the remote playback events and the current playlist's
/// song refreshes (both wake the song request page), and library changes (the current playlist, read by
/// the main window, the player and the song request catalog, takes the new song data).
/// Subscribed while the host runs.
/// </summary>
internal sealed class PluginEventWiring(
    EnsembleManager ensembleManager,
    RemotePlaybackLifecycle lifecycle,
    SongRequestService songRequests,
    SongFlowCoordinator songFlow,
    PlaylistManager playlistManager,
    DatabaseAccessor database,
    LiveSessionState liveState,
    LiveInputService live) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifecycle.Events.Published += songRequests.OnPlaybackEvent;
        playlistManager.CurrentPlaylistSongsRefreshed += songRequests.OnPlaybackEvent;
        ensembleManager.EnsembleStarted += lifecycle.OnEnsembleStarted;
        ensembleManager.EnsembleEnded += OnEnsembleEnded;
        database.Changed += OnLibraryChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        database.Changed -= OnLibraryChanged;
        ensembleManager.EnsembleEnded -= OnEnsembleEnded;
        ensembleManager.EnsembleStarted -= lifecycle.OnEnsembleStarted;
        playlistManager.CurrentPlaylistSongsRefreshed -= songRequests.OnPlaybackEvent;
        lifecycle.Events.Published -= songRequests.OnPlaybackEvent;
        return Task.CompletedTask;
    }

    // A live ensemble has no song: the live input decides (release keys, restart), the song flow is not involved.
    private void OnEnsembleEnded()
    {
        if (liveState.IsEnsemble)
            live.OnEnsembleEnded();
        else
            _ = songFlow.OnEnsembleEnded();
    }

    private void OnLibraryChanged(LibraryChange change)
    {
        // Playlists: songs removed from or added to the current playlist outside the player (Library, song collection)
        if ((change & (LibraryChange.Songs | LibraryChange.Tags | LibraryChange.Playlists)) != 0)
            _ = playlistManager.RefreshCurrentPlaylistSongsAsync(
                songDataChanged: (change & (LibraryChange.Songs | LibraryChange.Tags)) != 0);
    }
}
