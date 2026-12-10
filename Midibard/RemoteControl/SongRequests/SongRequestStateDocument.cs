using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.RemoteControl;

/// <summary>
/// The song request queue as saved in the playlist database, one document per character
/// (<see cref="Id"/> is the character's content ID). Only what can't be looked up is kept: songs are
/// stored by ID and rebuilt from the song library on restore (requests for deleted songs are dropped).
/// Times are UTC ticks: the database's DateTime mapping converts to local time on read.
/// </summary>
public sealed class SongRequestStateDocument
{
    public const string CollectionName = "song_request_state";

    public string Id { get; set; } = string.Empty;
    public long SavedAtTicks { get; set; }
    public long NextRequestId { get; set; }
    public List<SongRequestStateEntry> Entries { get; set; } = new();
    public SongRequestStateEntry? Current { get; set; }
    public List<SongRequestStateCooldown> SongCooldowns { get; set; } = new();
    public List<SongRequestStateVote> Votes { get; set; } = new();

    internal static SongRequestStateDocument From(string id, SongRequestQueueState state, DateTime savedAtUtc) => new()
    {
        Id = id,
        SavedAtTicks = savedAtUtc.Ticks,
        NextRequestId = state.NextRequestId,
        Entries = state.Entries.Select(SongRequestStateEntry.From).ToList(),
        Current = state.CurrentRequest == null ? null : SongRequestStateEntry.From(state.CurrentRequest),
        SongCooldowns = state.LastPlayedBySong
            .Select(pair => new SongRequestStateCooldown { SongId = pair.Key, PlayedAtTicks = pair.Value.Ticks })
            .ToList(),
        Votes = state.VoteByRequester
            .Select(pair => new SongRequestStateVote { RequesterId = pair.Key, RequestId = pair.Value })
            .ToList(),
    };

    internal DateTime SavedAtUtc => new(SavedAtTicks, DateTimeKind.Utc);

    /// <summary>Every song the document refers to, to look them up in one query.</summary>
    internal IEnumerable<int> SongIds()
        => (Entries ?? new()).Select(entry => entry.SongId)
            .Concat(Current == null ? Enumerable.Empty<int>() : new[] { Current.SongId })
            .Concat((SongCooldowns ?? new()).Select(item => item.SongId))
            .Distinct();

    /// <summary>The saved queue, with each song rebuilt by <paramref name="findSong"/>; songs it can't find are dropped.</summary>
    internal SongRequestQueueState ToState(Func<int, SongRequestSong?> findSong) => new(
        NextRequestId,
        (Entries ?? new())
            .Select(entry => entry.ToEntry(findSong))
            .OfType<SongRequestEntry>()
            .ToArray(),
        Current?.ToEntry(findSong),
        (SongCooldowns ?? new())
            .Where(item => findSong(item.SongId) != null)
            .GroupBy(item => item.SongId)
            .ToDictionary(group => group.Key, group => new DateTime(group.Max(item => item.PlayedAtTicks), DateTimeKind.Utc)),
        (Votes ?? new())
            .Where(item => !string.IsNullOrEmpty(item.RequesterId))
            .GroupBy(item => item.RequesterId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().RequestId, StringComparer.Ordinal));
}

public sealed class SongRequestStateEntry
{
    public long RequestId { get; set; }
    public int SongId { get; set; }
    public string RequesterId { get; set; } = string.Empty;
    public string RequesterName { get; set; } = string.Empty;
    public string ClientAddress { get; set; } = string.Empty;
    public long RequestedAtTicks { get; set; }
    public bool Pinned { get; set; }

    internal static SongRequestStateEntry From(SongRequestEntry entry) => new()
    {
        RequestId = entry.RequestId,
        SongId = entry.Song.SongId,
        RequesterId = entry.RequesterId,
        RequesterName = entry.RequesterName,
        ClientAddress = entry.ClientAddress,
        RequestedAtTicks = entry.RequestedAtUtc.Ticks,
        Pinned = entry.Pinned,
    };

    // Null when the song is no longer in the library.
    internal SongRequestEntry? ToEntry(Func<int, SongRequestSong?> findSong)
        => findSong(SongId) is { } song ? ToEntry(song) : null;

    private SongRequestEntry ToEntry(SongRequestSong song) => new(
        RequestId,
        song,
        RequesterId ?? string.Empty,
        RequesterName ?? string.Empty,
        ClientAddress ?? string.Empty,
        new DateTime(RequestedAtTicks, DateTimeKind.Utc),
        Pinned);
}

public sealed class SongRequestStateCooldown
{
    public int SongId { get; set; }
    public long PlayedAtTicks { get; set; }
}

public sealed class SongRequestStateVote
{
    public string RequesterId { get; set; } = string.Empty;
    public long RequestId { get; set; }
}
