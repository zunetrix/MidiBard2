using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MidiBard.RemoteControl;

internal sealed record SongRequestSong(
    int SongId,
    string Name,
    string Artist,
    long DurationMs);

internal sealed record SongRequestEntry(
    long RequestId,
    SongRequestSong Song,
    string RequesterId,
    string RequesterName,
    string ClientAddress,
    DateTime RequestedAtUtc,
    bool Pinned = false);

internal enum SongRequestRejection
{
    None,
    Disabled,
    Paused,
    QueueFull,
    RequesterLimit,
    AddressLimit,
    RequesterCooldown,
    RateLimited,
    AlreadyQueued,
    CurrentlyPlaying,
    SongCooldown,
    SongTooLong,
}

internal enum SongRequestVoteResult
{
    Voted,
    Unvoted,
    NotFound,
    Disabled,
    /// <summary>People can't vote for their own requests.</summary>
    OwnRequest,
}

/// <summary>Everything the queue keeps between sessions (see <see cref="SongRequestQueue.ExportState"/>).</summary>
internal sealed record SongRequestQueueState(
    long NextRequestId,
    IReadOnlyList<SongRequestEntry> Entries,
    SongRequestEntry? CurrentRequest,
    IReadOnlyDictionary<int, DateTime> LastPlayedBySong,
    IReadOnlyDictionary<string, long> VoteByRequester);

internal sealed record SongRequestAddResult(
    SongRequestEntry? Entry,
    SongRequestRejection Rejection,
    int RetryAfterSeconds = 0)
{
    public bool Accepted => Entry != null;
}

/// <summary>
/// In-memory queue of song requests made from the public request page and in game.
/// Thread-safe; holds no game state, so it can be unit tested on its own.
/// </summary>
/// <remarks>
/// The stored list is the queue order. On top of it:
/// <list type="bullet">
/// <item>Pinned requests ("Play next" by the performer) sit at the top and always go first.</item>
/// <item>With voting on, the request with the most votes (at least <c>VotesToPlayNext</c>) goes next;
/// votes reset whenever a request leaves the queue to play.</item>
/// <item><see cref="SongRequestQueueOrder.Fair"/> inserts new requests one per person per round;
/// <see cref="SongRequestQueueOrder.Random"/> draws the next request at random.</item>
/// </list>
/// <see cref="Snapshot"/> returns the effective order (pinned, vote leader, the rest).
/// </remarks>
internal sealed class SongRequestQueue
{
    // Protects the public endpoints from scripted flooding. Counts every public write attempt
    // (add, move, vote, cancel, rejected or not); how many songs a person may queue is up to the
    // owner-configurable limits (pending per requester/address, request cooldown).
    internal const int MaxAttemptsPerAddressPerMinute = 60;
    private static readonly TimeSpan ActionWindow = TimeSpan.FromMinutes(1);

    private readonly object _sync = new();
    private readonly List<SongRequestEntry> _entries = new();
    private readonly Dictionary<string, DateTime> _lastRequestByRequester = new(StringComparer.Ordinal);
    private readonly Dictionary<int, DateTime> _lastPlayedBySong = new();
    private readonly Dictionary<string, Queue<DateTime>> _attemptsByAddress = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _voteByRequester = new(StringComparer.Ordinal);
    private readonly Random _random;

    private SongRequestQueueOrder _order = SongRequestQueueOrder.Arrival;
    private bool _votingEnabled;
    private int _votesToPlayNext = SongRequestOptions.DefaultVotesToPlayNext;

    private long _nextRequestId = 1;
    private long _version = 1;
    private long _stateRevision;
    private TaskCompletionSource _changed = NewSignal();

    public SongRequestQueue(Random? random = null)
    {
        _random = random ?? new Random();
    }

    /// <summary>The request that was most recently taken from the queue for playback.</summary>
    public SongRequestEntry? CurrentRequest
    {
        get
        {
            lock (_sync)
                return _currentRequest;
        }
    }

    private SongRequestEntry? _currentRequest;

    public long Version
    {
        get
        {
            lock (_sync)
                return _version;
        }
    }

    /// <summary>
    /// Raised (inside the queue lock, on the thread that made the change) whenever something worth saving
    /// changed: a request added, removed, moved or taken, a vote, a cooldown. Handlers must not block or
    /// call back into the queue synchronously; schedule the work instead.
    /// </summary>
    public event Action? StateChanged;

    /// <summary>Moves on whenever something worth saving changed (not on playback-only notifications).</summary>
    public long StateRevision
    {
        get
        {
            lock (_sync)
                return _stateRevision;
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _entries.Count;
        }
    }

    public SongRequestQueueOrder Order
    {
        get
        {
            lock (_sync)
                return _order;
        }
    }

    public bool VotingEnabled
    {
        get
        {
            lock (_sync)
                return _votingEnabled;
        }
    }

    /// <summary>The pending requests in the order they will play (Random: the next one is drawn).</summary>
    public IReadOnlyList<SongRequestEntry> Snapshot()
    {
        lock (_sync)
            return EffectiveOrderLocked().ToArray();
    }

    /// <summary>Votes per pending request (requests without votes are left out).</summary>
    public IReadOnlyDictionary<long, int> VoteCounts()
    {
        lock (_sync)
            return VoteCountsLocked();
    }

    /// <summary>The request <paramref name="requesterId"/> voted for this round, if any.</summary>
    public long? VoteOf(string requesterId)
    {
        lock (_sync)
            return _voteByRequester.TryGetValue(requesterId, out var requestId) ? requestId : null;
    }

    /// <summary>
    /// Applies the queue settings. Changing the order rearranges the pending requests
    /// (Fair: one per person per round; Arrival and Random: request order). Turning voting off drops the votes.
    /// </summary>
    public void Configure(SongRequestQueueOrder order, bool votingEnabled, int votesToPlayNext)
    {
        lock (_sync)
        {
            var changed = false;
            if (order != _order)
            {
                _order = order;
                if (order == SongRequestQueueOrder.Fair)
                    RebuildFairLocked();
                else
                    SortByArrivalLocked();
                changed = true;
            }

            if (votingEnabled != _votingEnabled)
            {
                _votingEnabled = votingEnabled;
                _voteByRequester.Clear();
                changed = true;
            }

            if (votesToPlayNext != _votesToPlayNext)
            {
                _votesToPlayNext = votesToPlayNext;
                changed = true;
            }

            if (changed)
                BumpVersion();
        }
    }

    /// <summary>Signals waiting long-polls that something visible changed.</summary>
    public void NotifyChanged()
    {
        lock (_sync)
            BumpVersion(persist: false);
    }

    /// <summary>
    /// Completes when <see cref="Version"/> moves past <paramref name="knownVersion"/>
    /// or the timeout elapses. Never blocks a thread while waiting.
    /// </summary>
    public async Task WaitForChangeAsync(long knownVersion, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task signal;
        lock (_sync)
        {
            if (_version != knownVersion)
                return;
            signal = _changed.Task;
        }

        if (timeout <= TimeSpan.Zero)
            return;

        try
        {
            await signal.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            // Nothing changed; caller returns the current state.
        }
    }

    /// <summary>
    /// Admits one public write attempt from <paramref name="clientAddress"/>. Returns false, with the seconds
    /// until a slot frees up, when the address already made <see cref="MaxAttemptsPerAddressPerMinute"/>
    /// attempts in the last minute. A refused attempt is not counted, so it doesn't extend the wait.
    /// </summary>
    public bool TryBeginAction(string clientAddress, DateTime nowUtc, out int retryAfterSeconds)
    {
        lock (_sync)
        {
            var windowStart = nowUtc - ActionWindow;
            var attempts = HitsLocked(_attemptsByAddress, clientAddress, windowStart);
            if (attempts.Count >= MaxAttemptsPerAddressPerMinute)
            {
                var waitUntil = attempts.Peek() + ActionWindow;
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((waitUntil - nowUtc).TotalSeconds));
                return false;
            }

            retryAfterSeconds = 0;
            attempts.Enqueue(nowUtc);
            PruneAddressHits(_attemptsByAddress, windowStart);
            return true;
        }
    }

    private static Queue<DateTime> HitsLocked(
        Dictionary<string, Queue<DateTime>> hitsByAddress,
        string clientAddress,
        DateTime windowStart)
    {
        if (!hitsByAddress.TryGetValue(clientAddress, out var hits))
        {
            hits = new Queue<DateTime>();
            hitsByAddress[clientAddress] = hits;
        }

        while (hits.Count > 0 && hits.Peek() <= windowStart)
            hits.Dequeue();
        return hits;
    }

    public SongRequestAddResult TryAdd(
        SongRequestSong song,
        string requesterId,
        string requesterName,
        string clientAddress,
        int? currentSongId,
        SongRequestOptions options,
        DateTime nowUtc)
    {
        lock (_sync)
        {
            if (!options.Enabled)
                return Reject(SongRequestRejection.Disabled);
            if (!options.AcceptingRequests)
                return Reject(SongRequestRejection.Paused);

            if (options.MaxSongDurationSeconds > 0 &&
                song.DurationMs > options.MaxSongDurationSeconds * 1000L)
            {
                return Reject(SongRequestRejection.SongTooLong);
            }

            if (_entries.Any(entry => entry.Song.SongId == song.SongId))
                return Reject(SongRequestRejection.AlreadyQueued);
            if (currentSongId == song.SongId)
                return Reject(SongRequestRejection.CurrentlyPlaying);

            var songCooldown = SongCooldownRemainingLocked(song.SongId, options, nowUtc);
            if (songCooldown > TimeSpan.Zero)
                return Reject(SongRequestRejection.SongCooldown, songCooldown);

            if (_entries.Count >= options.MaxQueueSize)
                return Reject(SongRequestRejection.QueueFull);

            if (_entries.Count(entry => entry.RequesterId == requesterId) >= options.MaxPendingPerRequester)
                return Reject(SongRequestRejection.RequesterLimit);

            if (options.MaxPendingPerAddress > 0 &&
                _entries.Count(entry => entry.ClientAddress == clientAddress) >= options.MaxPendingPerAddress)
            {
                return Reject(SongRequestRejection.AddressLimit);
            }

            var requesterCooldown = RequesterCooldownRemainingLocked(requesterId, options, nowUtc);
            if (requesterCooldown > TimeSpan.Zero)
                return Reject(SongRequestRejection.RequesterCooldown, requesterCooldown);

            var entry = new SongRequestEntry(
                _nextRequestId++,
                song,
                requesterId,
                requesterName,
                clientAddress,
                nowUtc);

            InsertLocked(entry);
            _lastRequestByRequester[requesterId] = nowUtc;
            BumpVersion();
            return new SongRequestAddResult(entry, SongRequestRejection.None);
        }
    }

    /// <summary>
    /// Adds a request made by the performer in game. The public limits (queue size,
    /// cooldowns, per-person counts, pause) do not apply; only a song that is playing is refused.
    /// A song already queued is refused, unless <paramref name="atTop"/>: then it moves to the top.
    /// With <paramref name="atTop"/> the request is pinned: it plays next, before votes and the queue order.
    /// </summary>
    public SongRequestAddResult AddByPerformer(
        SongRequestSong song,
        string performerName,
        int? currentSongId,
        DateTime nowUtc,
        bool atTop = false)
    {
        lock (_sync)
        {
            if (currentSongId == song.SongId)
                return Reject(SongRequestRejection.CurrentlyPlaying);

            var existing = _entries.FindIndex(entry => entry.Song.SongId == song.SongId);
            if (existing >= 0)
            {
                if (!atTop)
                    return Reject(SongRequestRejection.AlreadyQueued);

                var pinned = PinLocked(existing);
                BumpVersion();
                return new SongRequestAddResult(pinned, SongRequestRejection.None);
            }

            var entry = new SongRequestEntry(
                _nextRequestId++,
                song,
                PerformerRequesterId,
                performerName,
                PerformerAddress,
                nowUtc,
                Pinned: atTop);

            InsertLocked(entry);
            BumpVersion();
            return new SongRequestAddResult(entry, SongRequestRejection.None);
        }
    }

    /// <summary>Requester ID of requests added in game; never a valid browser ID (too short).</summary>
    internal const string PerformerRequesterId = "performer";

    /// <summary>Shown as the address of requests added in game.</summary>
    internal const string PerformerAddress = "in game";

    /// <summary>Removes a request only when it belongs to <paramref name="requesterId"/>.</summary>
    public bool RemoveOwn(long requestId, string requesterId)
    {
        lock (_sync)
        {
            var index = _entries.FindIndex(entry =>
                entry.RequestId == requestId && entry.RequesterId == requesterId);
            if (index < 0)
                return false;

            _entries.RemoveAt(index);
            // Cancelling should not also cost the person their request cooldown.
            _lastRequestByRequester.Remove(requesterId);
            BumpVersion();
            return true;
        }
    }

    /// <summary>
    /// Swaps a request with the requester's own previous (<paramref name="direction"/> &lt; 0) or next one,
    /// so people choose which of their songs comes first without passing anyone else.
    /// False when it is not theirs, has no own neighbour that way, or one of the two is pinned.
    /// </summary>
    public bool MoveOwn(long requestId, string requesterId, int direction)
    {
        lock (_sync)
        {
            MaterializeEffectiveOrderLocked();
            var index = _entries.FindIndex(entry =>
                entry.RequestId == requestId && entry.RequesterId == requesterId);
            if (index < 0 || direction == 0)
                return false;

            var step = direction < 0 ? -1 : 1;
            var other = index + step;
            while (other >= 0 && other < _entries.Count && _entries[other].RequesterId != requesterId)
                other += step;

            if (other < 0 || other >= _entries.Count || _entries[index].Pinned || _entries[other].Pinned)
                return false;

            (_entries[index], _entries[other]) = (_entries[other], _entries[index]);
            BumpVersion();
            return true;
        }
    }

    /// <summary>
    /// One vote per person per round: votes for <paramref name="requestId"/>, moves the person's vote
    /// there, or takes it back when it already was there.
    /// </summary>
    public SongRequestVoteResult Vote(long requestId, string requesterId)
    {
        lock (_sync)
        {
            if (!_votingEnabled)
                return SongRequestVoteResult.Disabled;
            var entry = _entries.Find(item => item.RequestId == requestId);
            if (entry == null)
                return SongRequestVoteResult.NotFound;
            if (entry.RequesterId == requesterId)
                return SongRequestVoteResult.OwnRequest;

            SongRequestVoteResult result;
            if (_voteByRequester.TryGetValue(requesterId, out var current) && current == requestId)
            {
                _voteByRequester.Remove(requesterId);
                result = SongRequestVoteResult.Unvoted;
            }
            else
            {
                _voteByRequester[requesterId] = requestId;
                result = SongRequestVoteResult.Voted;
            }

            BumpVersion();
            return result;
        }
    }

    public bool Remove(long requestId)
    {
        lock (_sync)
        {
            var index = _entries.FindIndex(entry => entry.RequestId == requestId);
            if (index < 0)
                return false;

            _entries.RemoveAt(index);
            BumpVersion();
            return true;
        }
    }

    /// <summary>
    /// Moves one request to <paramref name="toIndex"/> of the effective order. Index 0 pins it
    /// ("Play next"); any other position unpins it.
    /// </summary>
    public bool Move(long requestId, int toIndex)
    {
        lock (_sync)
        {
            MaterializeEffectiveOrderLocked();
            var index = _entries.FindIndex(entry => entry.RequestId == requestId);
            if (index < 0)
                return false;

            if (toIndex <= 0)
            {
                PinLocked(index);
                BumpVersion();
                return true;
            }

            toIndex = Math.Clamp(toIndex, 0, _entries.Count - 1);
            var entry = _entries[index] with { Pinned = false };
            _entries.RemoveAt(index);
            _entries.Insert(toIndex, entry);
            BumpVersion();
            return true;
        }
    }

    /// <summary>Pins a request at the top: it plays next, before votes and the queue order.</summary>
    public bool PinToTop(long requestId) => Move(requestId, 0);

    /// <summary>
    /// Rearranges the pending requests one per person per round (pinned requests stay on top).
    /// Not in <see cref="SongRequestQueueOrder.Random"/>, where the order is not used.
    /// </summary>
    public bool RebalanceFairly()
    {
        lock (_sync)
        {
            if (_order == SongRequestQueueOrder.Random)
                return false;

            RebuildFairLocked();
            BumpVersion();
            return true;
        }
    }

    public int Clear()
    {
        lock (_sync)
        {
            var removed = _entries.Count;
            if (removed == 0)
                return 0;

            _entries.Clear();
            BumpVersion();
            return removed;
        }
    }

    /// <summary>
    /// Starts a new queue: drops the pending requests, the votes, the current request and every
    /// song and requester cooldown. Request IDs keep counting so pages never confuse old and new requests.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            _entries.Clear();
            _voteByRequester.Clear();
            _currentRequest = null;
            _lastPlayedBySong.Clear();
            _lastRequestByRequester.Clear();
            BumpVersion();
        }
    }

    /// <summary>
    /// Takes the next request whose song is still available: the pinned one, else the vote leader,
    /// else the first one (Random: one drawn at random). Requests for songs that are no longer in the
    /// active playlist are dropped on the way. Votes reset once a request is taken.
    /// </summary>
    public SongRequestEntry? TryDequeue(Func<int, bool> songIsAvailable)
    {
        lock (_sync)
        {
            var changed = false;
            try
            {
                while (_entries.Count > 0)
                {
                    var index = NextIndexLocked();
                    var entry = _entries[index];
                    _entries.RemoveAt(index);
                    changed = true;

                    if (!songIsAvailable(entry.Song.SongId))
                        continue;

                    _currentRequest = entry;
                    _voteByRequester.Clear();
                    return entry;
                }

                return null;
            }
            finally
            {
                if (changed)
                    BumpVersion();
            }
        }
    }

    /// <summary>
    /// Takes one specific request (the performer chose it), regardless of its position.
    /// Returns null when it is gone or its song is no longer available. Votes reset.
    /// </summary>
    public SongRequestEntry? TryTake(long requestId, Func<int, bool> songIsAvailable)
    {
        lock (_sync)
        {
            var index = _entries.FindIndex(entry => entry.RequestId == requestId);
            if (index < 0)
                return null;

            var entry = _entries[index];
            if (!songIsAvailable(entry.Song.SongId))
                return null;

            _entries.RemoveAt(index);
            _currentRequest = entry;
            _voteByRequester.Clear();
            BumpVersion();
            return entry;
        }
    }

    /// <summary>Drops requests whose song is no longer in the active playlist.</summary>
    public int RemoveUnavailable(Func<int, bool> songIsAvailable)
    {
        lock (_sync)
        {
            var removed = _entries.RemoveAll(entry => !songIsAvailable(entry.Song.SongId));
            if (removed > 0)
                BumpVersion();
            return removed;
        }
    }

    /// <summary>Drops the pending requests that match (for example, everything from a banned person).</summary>
    public int RemoveWhere(Func<SongRequestEntry, bool> predicate)
    {
        lock (_sync)
        {
            var removed = _entries.RemoveAll(entry => predicate(entry));
            if (removed > 0)
                BumpVersion();
            return removed;
        }
    }

    public void ClearCurrentRequest()
    {
        lock (_sync)
        {
            if (_currentRequest == null)
                return;

            _currentRequest = null;
            BumpVersion();
        }
    }

    public void MarkPlayed(int songId, DateTime nowUtc)
    {
        lock (_sync)
        {
            _lastPlayedBySong[songId] = nowUtc;
            BumpVersion();
        }
    }

    /// <summary>Lets a song be requested again right away. False when it had no cooldown entry.</summary>
    public bool ResetSongCooldown(int songId)
    {
        lock (_sync)
        {
            if (!_lastPlayedBySong.Remove(songId))
                return false;

            BumpVersion();
            return true;
        }
    }

    /// <summary>Lets every song be requested again right away. Returns how many entries were cleared.</summary>
    public int ResetAllSongCooldowns()
    {
        lock (_sync)
        {
            var count = _lastPlayedBySong.Count;
            if (count == 0)
                return 0;

            _lastPlayedBySong.Clear();
            BumpVersion();
            return count;
        }
    }

    public TimeSpan SongCooldownRemaining(int songId, SongRequestOptions options, DateTime nowUtc)
    {
        lock (_sync)
            return SongCooldownRemainingLocked(songId, options, nowUtc);
    }

    /// <summary>Songs that cannot be requested yet because they played recently.</summary>
    public IReadOnlyList<(int SongId, TimeSpan Remaining)> SongCooldowns(SongRequestOptions options, DateTime nowUtc)
    {
        lock (_sync)
        {
            return _lastPlayedBySong.Keys
                .Select(songId => (songId, SongCooldownRemainingLocked(songId, options, nowUtc)))
                .Where(item => item.Item2 > TimeSpan.Zero)
                .ToArray();
        }
    }

    public TimeSpan RequesterCooldownRemaining(string requesterId, SongRequestOptions options, DateTime nowUtc)
    {
        lock (_sync)
            return RequesterCooldownRemainingLocked(requesterId, options, nowUtc);
    }

    // Persistence

    /// <summary>What to save so the queue survives a restart (requester cooldowns and rate limits are left out).</summary>
    public SongRequestQueueState ExportState()
    {
        lock (_sync)
        {
            return new SongRequestQueueState(
                _nextRequestId,
                _entries.ToArray(),
                _currentRequest,
                new Dictionary<int, DateTime>(_lastPlayedBySong),
                new Dictionary<string, long>(_voteByRequester, StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Replaces the queue with a saved one. Requests that arrived before the load and do not clash
    /// with a saved one (same ID or song) are kept after the saved ones.
    /// </summary>
    public void ImportState(SongRequestQueueState state)
    {
        lock (_sync)
        {
            var saved = state.Entries.ToList();
            var savedIds = saved.Select(entry => entry.RequestId).ToHashSet();
            var savedSongs = saved.Select(entry => entry.Song.SongId).ToHashSet();
            var arrived = _entries
                .Where(entry => !savedIds.Contains(entry.RequestId) && !savedSongs.Contains(entry.Song.SongId))
                .ToArray();

            _entries.Clear();
            _entries.AddRange(saved);
            _entries.AddRange(arrived);

            _currentRequest ??= state.CurrentRequest;

            foreach (var (songId, playedAt) in state.LastPlayedBySong)
            {
                if (!_lastPlayedBySong.TryGetValue(songId, out var known) || known < playedAt)
                    _lastPlayedBySong[songId] = playedAt;
            }

            if (_votingEnabled)
            {
                foreach (var (requesterId, requestId) in state.VoteByRequester)
                    _voteByRequester.TryAdd(requesterId, requestId);
            }

            var maxId = _entries.Count > 0 ? _entries.Max(entry => entry.RequestId) : 0;
            _nextRequestId = Math.Max(Math.Max(_nextRequestId, state.NextRequestId), maxId + 1);
            BumpVersion();
        }
    }

    // Ordering

    // Pinned requests first, then the vote leader, then the rest in stored order.
    private List<SongRequestEntry> EffectiveOrderLocked()
    {
        var result = new List<SongRequestEntry>(_entries);
        var leader = VoteLeaderLocked();
        if (leader < 0)
            return result;

        var pinnedCount = LeadingPinnedCountLocked();
        if (leader < pinnedCount)
            return result;

        var entry = result[leader];
        result.RemoveAt(leader);
        result.Insert(pinnedCount, entry);
        return result;
    }

    // Stores the effective order, so a position the performer or a requester sees is the one changed.
    private void MaterializeEffectiveOrderLocked()
    {
        var effective = EffectiveOrderLocked();
        _entries.Clear();
        _entries.AddRange(effective);
    }

    private int NextIndexLocked()
    {
        if (_entries[0].Pinned)
            return 0;

        var leader = VoteLeaderLocked();
        if (leader >= 0)
            return leader;

        return _order == SongRequestQueueOrder.Random ? _random.Next(_entries.Count) : 0;
    }

    // The request with the most votes when it reached the threshold; ties go to the earlier one. -1 when none.
    private int VoteLeaderLocked()
    {
        if (!_votingEnabled || _voteByRequester.Count == 0)
            return -1;

        var counts = VoteCountsLocked();
        var best = -1;
        var bestVotes = 0;
        for (var index = 0; index < _entries.Count; index++)
        {
            if (!counts.TryGetValue(_entries[index].RequestId, out var votes))
                continue;
            if (votes >= _votesToPlayNext && votes > bestVotes)
            {
                best = index;
                bestVotes = votes;
            }
        }

        return best;
    }

    private Dictionary<long, int> VoteCountsLocked()
    {
        var counts = new Dictionary<long, int>();
        foreach (var requestId in _voteByRequester.Values)
            counts[requestId] = counts.GetValueOrDefault(requestId) + 1;
        return counts;
    }

    private int LeadingPinnedCountLocked()
    {
        var count = 0;
        while (count < _entries.Count && _entries[count].Pinned)
            count++;
        return count;
    }

    private SongRequestEntry PinLocked(int index)
    {
        var entry = _entries[index] with { Pinned = true };
        _entries.RemoveAt(index);
        _entries.Insert(0, entry);
        return entry;
    }

    private void InsertLocked(SongRequestEntry entry)
    {
        if (entry.Pinned)
            _entries.Insert(0, entry);
        else if (_order == SongRequestQueueOrder.Fair)
            _entries.Insert(FairInsertIndexLocked(entry.RequesterId), entry);
        else
            _entries.Add(entry);
    }

    // The round of the n-th pending request of a person: n, plus one when the song playing now is theirs
    // (they were just served). Songs added in game are always round 0.
    private int FairRound(string requesterId, int ordinal)
    {
        if (requesterId == PerformerRequesterId)
            return 0;
        return ordinal + (_currentRequest?.RequesterId == requesterId ? 1 : 0);
    }

    // After the last request whose round is not later than the new one's.
    private int FairInsertIndexLocked(string requesterId)
    {
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        var newRound = FairRound(requesterId, _entries.Count(entry => entry.RequesterId == requesterId));
        var index = LeadingPinnedCountLocked();

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var ordinal = ordinals.GetValueOrDefault(entry.RequesterId);
            ordinals[entry.RequesterId] = ordinal + 1;
            if (entry.Pinned)
                continue;

            if (FairRound(entry.RequesterId, ordinal) <= newRound)
                index = i + 1;
        }

        return index;
    }

    // Pinned first; then by round, keeping each person's own order and, within a round, the current order.
    private void RebuildFairLocked()
    {
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        var ranked = _entries
            .Select((entry, index) =>
            {
                var ordinal = ordinals.GetValueOrDefault(entry.RequesterId);
                ordinals[entry.RequesterId] = ordinal + 1;
                return (entry, index, round: FairRound(entry.RequesterId, ordinal));
            })
            .OrderBy(item => item.entry.Pinned ? 0 : 1)
            .ThenBy(item => item.entry.Pinned ? 0 : item.round)
            .ThenBy(item => item.index)
            .Select(item => item.entry)
            .ToArray();

        _entries.Clear();
        _entries.AddRange(ranked);
    }

    private void SortByArrivalLocked()
    {
        var sorted = _entries
            .OrderBy(entry => entry.Pinned ? 0 : 1)
            .ThenBy(entry => entry.Pinned ? 0 : entry.RequestId)
            .ToArray();

        _entries.Clear();
        _entries.AddRange(sorted);
    }

    private TimeSpan SongCooldownRemainingLocked(int songId, SongRequestOptions options, DateTime nowUtc)
    {
        if (options.SongCooldownMinutes <= 0 ||
            !_lastPlayedBySong.TryGetValue(songId, out var playedAt))
        {
            return TimeSpan.Zero;
        }

        var remaining = playedAt.AddMinutes(options.SongCooldownMinutes) - nowUtc;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private TimeSpan RequesterCooldownRemainingLocked(string requesterId, SongRequestOptions options, DateTime nowUtc)
    {
        if (options.RequestCooldownSeconds <= 0 ||
            !_lastRequestByRequester.TryGetValue(requesterId, out var requestedAt))
        {
            return TimeSpan.Zero;
        }

        var remaining = requestedAt.AddSeconds(options.RequestCooldownSeconds) - nowUtc;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private static void PruneAddressHits(Dictionary<string, Queue<DateTime>> hitsByAddress, DateTime windowStart)
    {
        if (hitsByAddress.Count < 256)
            return;

        foreach (var key in hitsByAddress
                     .Where(pair => pair.Value.Count == 0 || pair.Value.Last() < windowStart)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            hitsByAddress.Remove(key);
        }
    }

    // persist: false for notifications that change nothing worth saving (playback events).
    private void BumpVersion(bool persist = true)
    {
        if (persist)
        {
            _stateRevision++;
            PurgeVotesLocked();
            StateChanged?.Invoke();
        }

        _version++;
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    // Votes for requests that left the queue are given back.
    private void PurgeVotesLocked()
    {
        if (_voteByRequester.Count == 0)
            return;

        var pending = _entries.Select(entry => entry.RequestId).ToHashSet();
        foreach (var requesterId in _voteByRequester
                     .Where(pair => !pending.Contains(pair.Value))
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _voteByRequester.Remove(requesterId);
        }
    }

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static SongRequestAddResult Reject(SongRequestRejection rejection, TimeSpan retryAfter = default)
        => new(null, rejection, (int)Math.Ceiling(Math.Max(0, retryAfter.TotalSeconds)));

    /// <summary>
    /// A requester ID is a random secret created by the browser. It must look like
    /// one so arbitrary text never ends up as a dictionary key.
    /// </summary>
    public static bool IsValidRequesterId(string? requesterId)
    {
        if (requesterId == null || requesterId.Length is < 16 or > 64)
            return false;

        foreach (var c in requesterId)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Cleans an optional nickname. Falls back to a stable generated name ("Sleepy Chocobo #A3F2", see
    /// <see cref="GuestNameGenerator"/>) derived from the requester ID, so the secret ID itself is never shown.
    /// A typed nickname loses a trailing "#XXXX" tag so nobody can pass for someone else's generated name.
    /// </summary>
    public static string ResolveRequesterName(string? nickname, string requesterId, SongRequestOptions? options = null)
    {
        var cleaned = StripTag(CleanNickname(nickname));
        return cleaned.Length > 0 ? cleaned : DefaultRequesterName(requesterId, options);
    }

    public static string DefaultRequesterName(string requesterId, SongRequestOptions? options = null)
        => GuestNameGenerator.Generate(requesterId, options?.GuestNameAdjectives, options?.GuestNameNouns);

    /// <summary>Short public tag for a requester; does not reveal the requester ID.</summary>
    public static string RequesterTag(string requesterId) => GuestNameGenerator.Tag(requesterId);

    private static readonly System.Text.RegularExpressions.Regex TrailingTag =
        new(@"\s*#[0-9A-Fa-f]{4}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string StripTag(string nickname) => TrailingTag.Replace(nickname, string.Empty).Trim();

    public static string CleanNickname(string? nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
            return string.Empty;

        var builder = new StringBuilder(SongRequestOptions.MaxNameLength);
        var lastWasSpace = false;
        foreach (var c in nickname.Trim())
        {
            if (!char.IsWhiteSpace(c) && (char.IsControl(c) || char.IsSurrogate(c) || c is '<' or '>'))
                continue;

            if (char.IsWhiteSpace(c))
            {
                if (lastWasSpace)
                    continue;
                builder.Append(' ');
                lastWasSpace = true;
            }
            else
            {
                builder.Append(c);
                lastWasSpace = false;
            }

            if (builder.Length >= SongRequestOptions.MaxNameLength)
                break;
        }

        return builder.ToString().Trim();
    }
}
