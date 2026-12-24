namespace MidiBard.PartySync;

/// <summary>Uses party chat while play on multiple devices is on, IPC otherwise.</summary>
[AutoConstruct]
internal sealed partial class PartySyncSelector : IPartySync
{
    private readonly Configuration _config;
    private readonly IpcPartySync _ipc;
    private readonly ChatPartySync _chat;

    private IPartySync Current => _config.playOnMultipleDevices ? _chat : _ipc;

    public void LoadSong(int songIndex, Playlist.Playlist? playlist) => Current.LoadSong(songIndex, playlist);

    public void ShareMemberChoice(int songIndex) => Current.ShareMemberChoice(songIndex);

    public void SendTracks() => Current.SendTracks();

    public void OnTracksEdited(bool mayChangeInstruments) => Current.OnTracksEdited(mayChangeInstruments);

    public string? PendingUpdate => Current.PendingUpdate;

    public void Unequip() => Current.Unequip();
}
