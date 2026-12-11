using Dalamud.Plugin.Services;

using MidiBard.Control;

namespace MidiBard.RemoteControl;

/// <summary>
/// Feeds <see cref="RemoteControlStatusMonitor"/> a status fingerprint once per framework tick,
/// so remote clients get a StatusChanged event when the player, party or playlist state changes.
/// </summary>
internal sealed class RemoteControlStatusTicker : IFrameworkTickable
{
    private readonly Configuration _config;
    private readonly RemoteControlStatusMonitor _monitor;

    private readonly PlaylistNavigator _navigator;
    private readonly IPartyService _party;

    public RemoteControlStatusTicker(Configuration config, RemoteControlStatusMonitor monitor, PlaylistNavigator navigator, IPartyService party)
    {
        _party = party;
        _config = config;
        _navigator = navigator;
        _monitor = monitor;
    }

    public void Tick(IFramework framework)
    {
        var player = PlaybackControlAvailability.GetPlayerSnapshot();
        var playlist = _navigator.CurrentPlaylist;
        var config = _config;

        _monitor.Observe(new RemoteControlStatusFingerprint(
            player.PlayerLoaded,
            player.ClassJobId,
            _party.Current.IsInParty,
            _party.Current.IsLocalLeader,
            config.MonitorOnEnsemble,
            config.SyncClients,
            config.PlayMode,
            playlist?.Id,
            playlist?.Name ?? string.Empty,
            playlist?.IsTemp ?? false));
    }
}
