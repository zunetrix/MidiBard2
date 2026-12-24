using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using MidiBard.Control.MidiControl;

namespace MidiBard.PartySync;

/// <summary>
/// Names a playlist song in party chat commands: its number plus a hash of its file name, so devices with the same
/// songs in another order (or in another folder) load the same one. The hash is computed when a command is sent or
/// received, from the paths the loaded playlist already has: no file is opened and nothing is stored.
/// </summary>
[AutoConstruct]
internal sealed partial class PlaylistSongLocator
{
    public const int HashLength = 5;

    private readonly PlaylistNavigator _navigator;
    private readonly PlaybackSession _session;

    /// <summary>The hash of a song's file name, whatever its folder and letter case.</summary>
    public static string HashOf(string filePath) =>
        ShortCode.Of(Path.GetFileName(filePath).Normalize(NormalizationForm.FormC).ToLowerInvariant(), HashLength);

    /// <summary>
    /// Index of the song a command names, -1 when it is not in <paramref name="filePaths"/>. The song with that number
    /// wins when its hash matches; without a hash (a command typed by hand) the number alone decides.
    /// </summary>
    public static int Find(IReadOnlyList<string> filePaths, int songNumber, string? hash)
    {
        var index = songNumber - 1;
        var inRange = index >= 0 && index < filePaths.Count;
        if (hash == null)
            return inRange ? index : -1;

        if (inRange && HashOf(filePaths[index]) == hash)
            return index;

        for (var i = 0; i < filePaths.Count; i++)
        {
            if (HashOf(filePaths[i]) == hash)
                return i;
        }

        return -1;
    }

    /// <inheritdoc cref="Find(IReadOnlyList{string}, int, string?)"/>
    public int Find(int songNumber, string? hash) =>
        Find(_navigator.CurrentPlaylist?.Songs.Select(s => s.Song?.FilePath ?? string.Empty).ToList() ?? [], songNumber, hash);

    /// <summary>"12 7f3a2": the number and hash of the current playlist's song at <paramref name="songIndex"/>, as sent.</summary>
    public string Reference(int songIndex)
    {
        var path = _navigator.IsValidSongIndex(songIndex) ? _navigator.CurrentPlaylist?.Songs[songIndex].Song?.FilePath : null;
        return string.IsNullOrEmpty(path) ? $"{songIndex + 1}" : $"{songIndex + 1} {HashOf(path)}";
    }

    /// <summary>
    /// <see cref="Reference"/> of the loaded song; number 0 ("0 7f3a2") when it is not the playlist's current one: the
    /// current one still loading, or a song from elsewhere (e.g. played from the online library).
    /// </summary>
    public string LoadedReference()
    {
        if (LoadedNumber() is > 0 and var number)
            return Reference(number - 1);

        return _session.Current?.FileName is { Length: > 0 } fileName ? $"0 {HashOf(fileName)}" : "0";
    }

    /// <summary>Whether the song a command names is the one loaded here.</summary>
    public bool IsLoaded(int songNumber, string? hash) =>
        _session.IsLoaded && Matches(LoadedNumber(), _session.Current?.FileName, songNumber, hash);

    /// <summary>
    /// Whether a command names the loaded song: by the hash of its file name, or by its number when there is no hash.
    /// Number 0 without a hash is whatever is loaded.
    /// </summary>
    public static bool Matches(int loadedNumber, string? loadedFileName, int songNumber, string? hash) =>
        hash != null
            ? !string.IsNullOrEmpty(loadedFileName) && HashOf(loadedFileName) == hash
            : songNumber == 0 || loadedNumber == songNumber;

    private int LoadedNumber()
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
