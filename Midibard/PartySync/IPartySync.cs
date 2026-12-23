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

    /// <summary>
    /// A member who does not lead the party picked the song at <paramref name="songIndex"/>: the others load it too.
    /// Only for songs picked by hand (every client advances on its own); the leader's loads go through <see cref="LoadSong"/>.
    /// </summary>
    void ShareMemberChoice(int songIndex);

    /// <summary>Sends the loaded song's track setup; every client, this one included, applies it and equips its instrument.</summary>
    void SendTracks();

    /// <summary>The loaded song's tracks were edited on this client. Sends nothing: the leader does, with <see cref="SendTracks"/>.</summary>
    void OnTracksEdited();

    /// <summary>The leader edited the loaded song's tracks and the other devices do not have the change yet.</summary>
    bool HasUnsentTracks { get; }

    /// <summary>Every client, this one included, puts the instrument away. Only this one when it does not lead the party.</summary>
    void Unequip();
}
