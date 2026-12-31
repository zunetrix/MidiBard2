using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace MidiBard.BardSync.Link;

/// <summary>
/// The songs this computer has, found by content: the same song may have another name or folder on each computer.
/// Received songs are saved in one folder. The name comes from the network, so only its last part is used, and an
/// existing file is never overwritten.
/// </summary>
/// <param name="folder">Where received songs go; read each time.</param>
/// <param name="libraryPaths">Files of the song library, tried when they have the name of the song.</param>
/// <param name="isReadable">Whether a file can be read as MIDI.</param>
internal sealed class SyncSongStore(Func<string> folder, Func<IEnumerable<string>> libraryPaths, Func<string, bool> isReadable)
{
    public const int MaxBytes = 4 * 1024 * 1024;
    private const int MaxNameLength = 120;
    private static readonly TimeSpan LibraryAge = TimeSpan.FromSeconds(30);
    private static readonly string[] ReservedNames =
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(0, 10).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })];

    private readonly object _gate = new();
    private readonly Dictionary<string, (long Size, DateTime ModifiedAt, string Hash)> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<string, string>? _library;
    private DateTime _libraryReadAt;

    public static string GetHash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    public static bool IsMidiFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mid" or ".midi";

    /// <summary>The path of a song on this computer, or null. Reads the disk: not for the framework thread.</summary>
    public string? Find(string hash, string fileName, long size)
    {
        lock (_gate)
        {
            return FindIn(EnumerateFolder(), hash, size) ?? FindIn(GetLibrary()[GetName(fileName)], hash, size);
        }
    }

    /// <summary>Saves a received song. Not for the framework thread.</summary>
    public SyncSongReply Save(SyncSongData song)
    {
        if (song.Data.Length is 0 or > MaxBytes)
            return Fail("the file is empty or too big");
        if (GetHash(song.Data) != song.Hash)
            return Fail("the file arrived damaged");
        if (CleanName(song.FileName) is not { } name)
            return Fail("not a MIDI file");

        lock (_gate)
        {
            string? temporary = null;
            try
            {
                if (FindIn(EnumerateFolder(), song.Hash, song.Data.Length) != null)
                    return new SyncSongReply(song.Hash, SyncSongState.AlreadyThere);

                var target = Directory.CreateDirectory(folder()).FullName;
                temporary = Path.Combine(target, $"{Guid.NewGuid():N}.part");
                File.WriteAllBytes(temporary, song.Data);
                if (!isReadable(temporary))
                    return Fail("not a MIDI file");

                MoveToFreeName(temporary, target, name);
                return new SyncSongReply(song.Hash, SyncSongState.Saved);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Without the message: it has the path, which the host must not see
                return Fail(e is UnauthorizedAccessException ? "no permission to write in the folder for received songs" : "could not write in the folder for received songs");
            }
            finally
            {
                DeleteTemporary(temporary);
            }
        }

        SyncSongReply Fail(string problem) => new(song.Hash, SyncSongState.Failed, problem);
    }

    /// <summary>A file name that is safe to create here, or null when it is not a MIDI file.</summary>
    internal static string? CleanName(string fileName)
    {
        var name = GetName(fileName);
        var extension = Path.GetExtension(name);
        if (!IsMidiFile(name))
            return null;

        var stem = string.Concat(name[..^extension.Length].Select(c => c < ' ' || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        if (stem.Length > MaxNameLength)
            stem = stem[..MaxNameLength].TrimEnd(' ', '.');
        // Windows also reserves "CON.anything"
        if (stem.Length == 0 || ReservedNames.Contains(stem.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase))
            stem = "_" + stem;
        return stem + extension.ToLowerInvariant();
    }

    private static string GetName(string fileName) => fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];

    private static void MoveToFreeName(string temporary, string target, string name)
    {
        for (var i = 1; ; i++)
        {
            var numbered = i == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            var path = Path.Combine(target, numbered);
            if (File.Exists(path) || Directory.Exists(path))
                continue;
            try
            {
                File.Move(temporary, path, overwrite: false);
                return;
            }
            catch (IOException) when (File.Exists(path))
            {
                // Taken in the meantime: the next number
            }
        }
    }

    private static void DeleteTemporary(string? temporary)
    {
        try
        {
            if (temporary != null)
                File.Delete(temporary); // already moved when it was saved
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private IEnumerable<string> EnumerateFolder()
        => Directory.Exists(folder())
            ? Directory.EnumerateFiles(folder(), "*.mid*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(IsMidiFile)
            : [];

    private ILookup<string, string> GetLibrary()
    {
        if (_library == null || DateTime.UtcNow - _libraryReadAt > LibraryAge)
        {
            _library = libraryPaths().Where(p => !string.IsNullOrWhiteSpace(p)).ToLookup(GetName, StringComparer.OrdinalIgnoreCase);
            _libraryReadAt = DateTime.UtcNow;
        }

        return _library;
    }

    // Only files of the same size are read
    private string? FindIn(IEnumerable<string> paths, string hash, long size)
    {
        foreach (var path in paths)
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length == size && GetHash(file) == hash)
                    return path;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Can't be read: not a match
            }
        }

        return null;
    }

    private string GetHash(FileInfo file)
    {
        if (_hashes.TryGetValue(file.FullName, out var known) && known.Size == file.Length && known.ModifiedAt == file.LastWriteTimeUtc)
            return known.Hash;
        var hash = GetHash(File.ReadAllBytes(file.FullName));
        _hashes[file.FullName] = (file.Length, file.LastWriteTimeUtc, hash);
        return hash;
    }
}
