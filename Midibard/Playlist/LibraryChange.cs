using System;

namespace MidiBard.Playlist;

/// <summary>What part of the song library a database change touched.</summary>
[Flags]
public enum LibraryChange
{
    None = 0,
    Songs = 1 << 0,
    Playlists = 1 << 1,
    Tags = 1 << 2,
    All = Songs | Playlists | Tags,
}

/// <summary>
/// Collects library changes from any thread and hands them out in batches: a batch is due once no change
/// arrived for <see cref="QuietPeriodMs"/>, or <see cref="MaxDelayMs"/> after its first change (so a long
/// bulk operation still refreshes the views now and then).
/// </summary>
public sealed class LibraryChangeTracker
{
    public const long QuietPeriodMs = 150;
    public const long MaxDelayMs = 1000;

    private readonly object _sync = new();
    private LibraryChange _pending;
    private long _firstChangeMs;
    private long _lastChangeMs;

    public void Add(LibraryChange change, long nowMs)
    {
        if (change == LibraryChange.None) return;
        lock (_sync)
        {
            if (_pending == LibraryChange.None) _firstChangeMs = nowMs;
            _pending |= change;
            _lastChangeMs = nowMs;
        }
    }

    /// <summary>The pending changes when the batch is due (and clears them), otherwise <see cref="LibraryChange.None"/>.</summary>
    public LibraryChange TakeDue(long nowMs)
    {
        lock (_sync)
        {
            if (_pending == LibraryChange.None) return LibraryChange.None;
            if (nowMs - _lastChangeMs < QuietPeriodMs && nowMs - _firstChangeMs < MaxDelayMs)
                return LibraryChange.None;

            var due = _pending;
            _pending = LibraryChange.None;
            return due;
        }
    }

    /// <summary>Monotonic milliseconds for <see cref="Add"/> and <see cref="TakeDue"/>.</summary>
    public static long NowMs => Environment.TickCount64;
}
