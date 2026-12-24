using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Control.MidiControl.PlaybackInstance;
using MidiBard.Managers;

namespace MidiBard.PartySync;

/// <summary>Party sync through party chat, for clients on different computers. They all have the same playlist.</summary>
[AutoConstruct]
internal sealed partial class ChatPartySync : IPartySync
{
    private readonly Configuration _config;
    private readonly IPartyService _party;
    private readonly PlaybackSession _session;
    private readonly LoadedSongNumber _loadedSong;
    private readonly PartyChatSender _sender;
    private readonly InstrumentSwitcher _instrumentSwitcher;
    private readonly MidiFileConfigManager _midiFileConfigs;

    // the loaded song whose tracks were edited since they were last sent; another song starts clean
    private BardPlayback? _editedPlayback;

    public bool HasUnsentTracks =>
        _editedPlayback != null && _sender.CanCommandParty && ReferenceEquals(_editedPlayback, _session.Current);

    public void OnTracksEdited() => _editedPlayback = _session.Current;

    public void LoadSong(int songIndex, Playlist.Playlist? playlist) => _sender.SendLoad(songIndex);

    public void ShareMemberChoice(int songIndex) => _sender.SendMemberLoad(songIndex);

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
            foreach (var command in TrackSetup.Format(_loadedSong.Get(), parts))
                _sender.SendApplied(command);

            _editedPlayback = null;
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
