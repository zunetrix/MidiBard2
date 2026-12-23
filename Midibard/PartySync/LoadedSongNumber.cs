using System;
using System.IO;

using MidiBard.Control.MidiControl;

namespace MidiBard.PartySync;

/// <summary>The playlist number of the song that is loaded, which play on multiple devices uses to name a song.</summary>
[AutoConstruct]
internal sealed partial class LoadedSongNumber
{
    private readonly PlaylistNavigator _navigator;
    private readonly PlaybackSession _session;

    /// <summary>
    /// 1-based, or 0 when the loaded song is not the playlist's current one: nothing loaded, the current one still
    /// loading, or a song from elsewhere (e.g. played from the online library).
    /// </summary>
    public int Get()
    {
        var index = _navigator.CurrentSongIndex;
        if (!_navigator.IsValidSongIndex(index) || _session.Current is not { } playback)
            return 0;

        var path = _navigator.CurrentPlaylist?.Songs[index].Song?.FilePath;
        return path != null &&
               string.Equals(Path.GetFileName(path), Path.GetFileName(playback.FilePath), StringComparison.OrdinalIgnoreCase)
            ? index + 1
            : 0;
    }
}
