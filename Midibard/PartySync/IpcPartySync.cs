using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Ipc;
using MidiBard.Resources;

namespace MidiBard.PartySync;

/// <summary>Party sync between the clients of the same computer.</summary>
[AutoConstruct]
internal sealed partial class IpcPartySync : IPartySync
{
    private readonly IpcProvider _ipc;
    private readonly PlaybackSession _session;
    private readonly InstrumentSwitcher _instrumentSwitcher;
    private readonly IPartyService _party;
    private readonly PendingTrackEdits _edits;

    public void LoadSong(int songIndex, Playlist.Playlist? playlist) => _ipc.LoadPlayback(songIndex, playlist);

    // on the same computer only the leader changes the song
    public void ShareMemberChoice(int songIndex) { }

    public void SendTracks()
    {
        if (_session.Current?.MidiFileConfig is { } config)
            _ipc.UpdateMidiFileConfig(config);

        _ipc.UpdateInstrument(true);
        _edits.Clear();
    }

    // the track list sends each edit to the clients of this computer as it is made: only equipping waits
    public void OnTracksEdited(bool mayChangeInstruments)
    {
        if (mayChangeInstruments)
            _edits.Mark();
    }

    public string? PendingUpdate =>
        _edits.Any && _party.Current.IsPartyLeader ? Language.ensemble_instruments_pending : null;

    public void Unequip()
    {
        _ipc.UpdateInstrument(false); // the other clients
        _instrumentSwitcher.SwitchToContinue(0); // always self-unequip directly
    }
}
