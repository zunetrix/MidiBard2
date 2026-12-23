namespace MidiBard.PartySync;

/// <summary>
/// How the party leader drives the other clients of an ensemble. The clients of the same computer are reached by
/// IPC (<see cref="IpcPartySync"/>); with play on multiple devices on, everything goes through party chat
/// (<see cref="ChatPartySync"/>). Inject this interface: it picks the right one at each call (<see cref="PartySyncSelector"/>).
/// </summary>
internal interface IPartySync
{
    /// <summary>Loads the song at <paramref name="songIndex"/> of <paramref name="playlist"/> on the other clients.</summary>
    void LoadSong(int songIndex, Playlist.Playlist? playlist);

    /// <summary>Sends the loaded song's track setup; every client, this one included, applies it and equips its instrument.</summary>
    void SendTracks();

    /// <summary>Every client, this one included, puts the instrument away. Only this one when it does not lead the party.</summary>
    void Unequip();
}
