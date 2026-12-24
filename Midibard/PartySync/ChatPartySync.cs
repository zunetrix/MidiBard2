using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Managers;
using MidiBard.Resources;

namespace MidiBard.PartySync;

/// <summary>Party sync through party chat, for clients on different computers. They all have the same songs in the playlist.</summary>
[AutoConstruct]
internal sealed partial class ChatPartySync : IPartySync
{
    private readonly Configuration _config;
    private readonly IPartyService _party;
    private readonly PlaybackSession _session;
    private readonly PlaylistSongLocator _songs;
    private readonly PartyChatSender _sender;
    private readonly InstrumentSwitcher _instrumentSwitcher;
    private readonly MidiFileConfigManager _midiFileConfigs;
    private readonly PendingTrackEdits _edits;

    // nothing is sent while editing, so every edit waits
    public void OnTracksEdited(bool mayChangeInstruments) => _edits.Mark();

    public string? PendingUpdate =>
        _edits.Any && _sender.CanCommandParty ? Language.pmd_tracks_unsent : null;

    public void LoadSong(int songIndex, Playlist.Playlist? playlist) => _sender.SendLoad(_songs.Reference(songIndex));

    public void ShareMemberChoice(int songIndex) => _sender.SendMemberLoad(_songs.Reference(songIndex));

    public void SendTracks()
    {
        if (_session.Current is not { } playback)
            return;

        if (_sender.CanCommandParty && playback.MidiFileConfig is { } config)
        {
            var parts = TrackSetup.GetParts(
                config,
                _midiFileConfigs.GetMidiConfigFromTrack(playback.TrackInfos),
                _party.Current,
                track => MidiFileConfig.GetFirstCidInParty(track, _config.EnsembleMemberConfigs));
            foreach (var command in TrackSetup.Format(_songs.LoadedReference(), parts))
                _sender.SendApplied(command);

            _edits.Clear();
        }

        // this client has the setup already
        playback.SyncTrackStatusWithMidiFileConfig();
        _instrumentSwitcher.SwitchToContinue(playback.GetInstrumentId());
    }

    public void Unequip()
    {
        // only the leader closes the party (the chat echo closes this client too)
        if (!_sender.SendClose())
            _instrumentSwitcher.SwitchToContinue(0);
    }
}
