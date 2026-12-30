namespace MidiBard.Ipc;

public enum IpcMessageType
{
    LoadPlaylist,
    RemoveTrackIndex,
    MoveSongToIndex,
    ChangeSongPlayedStatus,
    ResetAllSongsPlayedStatus,
    LoadPlaybackIndex,

    UpdateMidiFileConfig,
    SetInstrument,
    UpdateDefaultPerformer,

    SetOption,
    ShowWindow,
    SyncAllSettings,
    PlaybackSpeed,
    GlobalTranspose,
    MoveToTime,
    ReloadLyrics,
    SendDownloadedSong,

    ErrPlaybackNull,

    DisconnectDatabase,
    ReconnectDatabase,

    LoadTempPlaylist,

    ArmHeartbeatSync,

    ChangelogSeen,

    KeyboardSettings,

    // live input (MidiEvent carries the notes)
    MidiEvent,
    LiveSession,
    LivePanic,
    LiveEquip,
    LivePresets,

    LoadTempPlayback,

    SoloSyncTest,
    SoloSyncTestDelays,
    SoloSyncMessage,
    SoloSyncLink,
    SoloSyncSongSettings,
    SoloSyncRecord,
}
