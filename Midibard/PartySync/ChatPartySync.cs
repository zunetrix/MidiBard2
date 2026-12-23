using MidiBard.Control.CharacterControl;

namespace MidiBard.PartySync;

/// <summary>Party sync through party chat, for clients on different computers. They all have the same playlist.</summary>
[AutoConstruct]
internal sealed partial class ChatPartySync : IPartySync
{
    private readonly PartyChatSender _sender;
    private readonly InstrumentSwitcher _instrumentSwitcher;

    public void LoadSong(int songIndex, Playlist.Playlist? playlist) => _sender.SendLoad(songIndex);

    public void SendTracks() => _sender.SendUpdateInstrument();

    public void Unequip()
    {
        // only the leader closes the party (the chat echo closes this client too)
        if (!_sender.SendClose())
            _instrumentSwitcher.SwitchToContinue(0);
    }
}
