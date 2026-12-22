using System;
using System.Linq;

using MidiBard.Managers;

namespace MidiBard.Ipc;

internal partial class IpcProvider
{
    /// <summary>
    /// Loads the song at <paramref name="index"/> of <paramref name="playlist"/> on the other clients. The message
    /// says which playlist the index is for (the temp playlist goes whole, it is not in the database), so a client
    /// opened after the playlist was sent still loads the right song.
    /// </summary>
    public void LoadPlayback(int index, Playlist.Playlist? playlist)
    {
        if (!Plugin.Party.Current.IsPartyLeader || _config.playOnMultipleDevices) return;

        var message = playlist is { IsTemp: true }
            ? new IpcMessage(
                IpcMessageType.LoadTempPlayback,
                index.ToBytesUnmanaged(),
                playlist.Songs.Select(ps => ps.Song?.FilePath ?? string.Empty).ToArray())
            : IpcMessage.Create(IpcMessageType.LoadPlaybackIndex, (index, playlist?.Id ?? 0));
        BroadCast(message.Serialize());
    }

    public void UpdateMidiFileConfig(MidiFileConfig midiFileConfig)
    {
        var message = IpcMessage.Create(IpcMessageType.UpdateMidiFileConfig, midiFileConfig.JsonSerialize()).Serialize();
        BroadCast(message, includeSelf: true);
    }

    public void UpdateInstrument(bool takeout)
    {
        if (!Plugin.Party.Current.IsPartyLeader || _config.playOnMultipleDevices) return;

        var message = IpcMessage.Create(IpcMessageType.SetInstrument, takeout).Serialize();
        BroadCast(message, includeSelf: true);
    }

    public void PlaybackSpeed(float playbackSpeed)
    {
        if (!Plugin.Party.Current.IsPartyLeader) return;

        var message = IpcMessage.Create(IpcMessageType.PlaybackSpeed, playbackSpeed).Serialize();
        BroadCast(message);
    }

    public void GlobalTranspose(int transpose)
    {
        var message = IpcMessage.Create(IpcMessageType.GlobalTranspose, transpose).Serialize();
        BroadCast(message);
    }

    public void SetPlaybackTime(TimeSpan time)
    {
        var message = IpcMessage.Create(IpcMessageType.MoveToTime, time).Serialize();
        BroadCast(message);
    }

    public void SendDownloadedSong(string filename, byte[] mididata)
    {
        if (!Plugin.Party.Current.IsPartyLeader || _config.playOnMultipleDevices) return;

        var message = IpcMessage.Create(IpcMessageType.SendDownloadedSong, mididata).Serialize();
        BroadCast(message);
    }

    public void ErrPlaybackNull(string characterName)
    {
        var message = IpcMessage.Create(IpcMessageType.ErrPlaybackNull, characterName).Serialize();
        BroadCast(message, includeSelf: true);
    }

    // Broadcasts arm-heartbeat-sync to all same-machine clients (includeSelf: true arms the leader too).
    // targetActorId = 0 means "accept the first heartbeat from any valid performer".
    public void ArmHeartbeatSync(uint targetEntityId)
    {
        var message = IpcMessage.Create(IpcMessageType.ArmHeartbeatSync, targetEntityId).Serialize();
        BroadCast(message, includeSelf: true);
    }
}
