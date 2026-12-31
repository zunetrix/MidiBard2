using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using ZuneCommon.Web.WebSockets;

namespace MidiBard.BardSync.Link;

/// <summary>A client of another computer, connected here.</summary>
internal sealed record SyncRemote(SyncMember Member, bool Ready, double RoundTripMs);

/// <summary>A song sent to one computer.</summary>
internal sealed record SyncTransfer(string FileName, string To, SyncSongState State, string Problem = "");

/// <summary>
/// Host side of the connection between computers: a WebSocket route on the remote control server, open only while the
/// session is shared and with a key of its own. Each remote client has one connection; the clients of one computer share
/// its clock, so their pings are put together. Every instant is converted here (<see cref="SyncClockShift"/>).
/// Safe from any thread; the events are raised on the thread that caused them.
/// </summary>
internal sealed class SyncLinkHost : IDisposable
{
    public const string Route = "/bard-sync/ws";

    /// <summary>Remote clients only send small messages (the server closes the connection over it).</summary>
    public const int MaxIncomingBytes = 64 * 1024;

    private const int MaxRemotes = 64;
    private const int MaxTextLength = 200;

    /// <summary>Pings answered before the clock of a computer is trusted: the first ones go quickly.</summary>
    private const int ReadySamples = 8;
    private static readonly TimeSpan FirstPings = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LaterPings = TimeSpan.FromSeconds(2);

    /// <summary>A connection silent for this long is dead (the tunnel does not always say so).</summary>
    private const double SilenceMs = 15000;

    /// <summary>During a song the offset of a computer does not change, unless it was this wrong.</summary>
    private const double WrongOffsetMs = 100;

    private static readonly TimeSpan SongTimeout = TimeSpan.FromSeconds(60);

    private sealed class Machine
    {
        public SyncClockEstimator Clock { get; } = new();

        /// <summary>Its clock minus this one, as used in the messages.</summary>
        public double OffsetMs { get; set; }
        public bool Ready => Clock.Count >= ReadySamples;
    }

    private sealed class Connection(WebSocketSession session, double nowMs)
    {
        public WebSocketSession Session { get; } = session;
        public SyncMember? Member { get; set; }
        public Machine? Machine { get; set; }
        public double HeardMs { get; set; } = nowMs;
        public (int Id, double SentMs) Ping { get; set; }
        public ConcurrentDictionary<string, TaskCompletionSource<SyncSongReply>> Replies { get; } = new();
        public bool Ready => Machine?.Ready == true && Session.IsOpen;
    }

    private readonly Func<double> _clock;
    private readonly string _machineId;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Connection> _connections = [];
    private readonly Dictionary<string, Machine> _machines = [];
    private IReadOnlyList<SyncMember> _locals = [];
    private ulong _ownCid;
    private volatile string? _key;
    private bool _playing;

    private readonly List<SyncTransfer> _transfers = [];
    private CancellationTokenSource? _sending;

    /// <param name="clock">This computer's clock (<see cref="SyncClock"/>).</param>
    /// <param name="machineId">This computer (<see cref="SyncMachine.Id"/>).</param>
    public SyncLinkHost(Func<double> clock, string machineId)
    {
        _clock = clock;
        _machineId = machineId;
        Authorizer = new BearerTokenAuthorizer(() => _key) { UnauthorizedMessage = "This Bard Sync invite is not valid (any more)." };
    }

    /// <summary>The key remote clients need, or null while nothing is shared.</summary>
    public string? Key => _key;

    public bool IsSharing => _key != null;

    public IHttpAuthorizer Authorizer { get; }

    /// <summary>A message of a remote client, already on this computer's clock. Not on the framework thread.</summary>
    public event Action<SyncMessage>? Received;

    /// <summary>A remote client came, left or changed. Not on the framework thread.</summary>
    public event Action? RemotesChanged;

    public IReadOnlyList<SyncRemote> Remotes
    {
        get
        {
            lock (_gate)
            {
                return _connections.Values.Where(c => c.Member != null && c.Session.IsOpen)
                    .Select(c => new SyncRemote(c.Member!, c.Ready, c.Machine!.Clock.RoundTripMs))
                    .OrderBy(r => r.Member.MachineId).ThenBy(r => r.Member.Cid)
                    .ToList();
            }
        }
    }

    /// <summary>Opens the route with a new key: old invites stop working.</summary>
    public void Share()
    {
        Stop();
        _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    public void Stop()
    {
        _key = null;
        CancelSongs();
        List<Connection> connections;
        lock (_gate)
            connections = _connections.Values.ToList();
        foreach (var connection in connections)
            Refuse(connection.Session, "The host stopped sharing the session.");
    }

    // ==================== Connections ====================

    /// <summary>Runs one connection until it ends (<see cref="HttpRouter.MapWebSocket"/>).</summary>
    public async Task HandleAsync(WebSocketSession session)
    {
        var connection = new Connection(session, _clock());
        bool full;
        lock (_gate)
        {
            full = _connections.Count >= MaxRemotes;
            if (!full)
                _connections[session.Id] = connection;
        }

        if (full)
            Refuse(session, "Too many clients are connected.");

        using var ended = new CancellationTokenSource();
        var pings = PingAsync(connection, ended.Token);
        try
        {
            await session.RunAsync((_, message) =>
            {
                // The time first: it is what the pings are for
                var now = _clock();
                if (message.IsText && message.ReadJson<SyncLinkMessage>() is { } link)
                    Handle(connection, link, now);
                return Task.CompletedTask;
            });
        }
        finally
        {
            ended.Cancel();
            await pings;
            lock (_gate)
            {
                _connections.Remove(session.Id);
                // The computer may restart before it comes back, and with it its clock
                if (!_playing && connection.Member is { } member && _connections.Values.All(c => c.Member?.MachineId != member.MachineId))
                    _machines.Remove(member.MachineId);
            }

            foreach (var reply in connection.Replies.Values)
                reply.TrySetCanceled();
            OnRemotesChanged();
        }
    }

    private async Task PingAsync(Connection connection, CancellationToken ended)
    {
        var id = 0;
        try
        {
            while (!ended.IsCancellationRequested)
            {
                bool dead, settled;
                lock (_gate)
                {
                    var now = _clock();
                    dead = now - connection.HeardMs > SilenceMs;
                    settled = connection.Machine?.Ready != false;
                    connection.Ping = (++id, now);
                }

                if (dead)
                {
                    connection.Session.Abort();
                    return;
                }

                connection.Session.TrySendJson(new SyncLinkMessage { Ping = new SyncPing(id) });
                await Task.Delay(settled ? LaterPings : FirstPings, ended);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void Refuse(WebSocketSession session, string reason)
    {
        session.TrySendJson(new SyncLinkMessage { Refused = reason });
        session.Close(description: "refused");
    }

    private void Handle(Connection connection, SyncLinkMessage link, double now)
    {
        lock (_gate)
            connection.HeardMs = now;

        if (link.Hello is { } hello)
            HandleHello(connection, hello);
        else if (link.Pong is { } pong)
            HandlePong(connection, pong, now);
        else if (link.SongReply is { } reply && connection.Replies.TryRemove(reply.Hash, out var waiting))
            waiting.TrySetResult(reply with { Problem = Trim(reply.Problem) });
        else if (link.Message is { } sync)
            HandleMessage(connection, sync);
    }

    private void HandleHello(Connection connection, SyncHello hello)
    {
        var member = hello.Member with { Name = Trim(hello.Member.Name) };
        var problem = hello.Version != SyncHello.CurrentVersion ? "The host has another version of MidiBard: update both."
            : member.Cid == 0 || member.MachineId.Length is 0 or > 64 ? "Log in first."
            : member.MachineId == _machineId ? "This client is on the host's computer: it takes part without connecting. If it is another computer, both have the same name: change one."
            : null;

        Connection? replaced = null;
        if (problem == null)
        {
            lock (_gate)
            {
                // One client per connection
                if (connection.Member is { } known && (known.Cid != member.Cid || known.MachineId != member.MachineId))
                    return;
                if (_locals.Any(l => l.Cid == member.Cid))
                    problem = "This character is already on the host's computer.";
                // It reconnected before the old connection was seen as dead
                replaced = _connections.Values.FirstOrDefault(c => c != connection && c.Member?.Cid == member.Cid);
                if (replaced?.Member?.MachineId is { } other && other != member.MachineId)
                    problem = "This character is already connected from another computer.";
                if (problem != null)
                    replaced = null;
                else if (!_machines.TryGetValue(member.MachineId, out var machine))
                    _machines[member.MachineId] = connection.Machine = new Machine();
                else
                    connection.Machine = machine;
                if (problem == null)
                    connection.Member = member;
            }
        }

        if (problem != null)
        {
            Refuse(connection.Session, problem);
            return;
        }

        replaced?.Session.Abort();
        OnRemotesChanged();
    }

    private void HandlePong(Connection connection, SyncPong pong, double now)
    {
        bool becameReady;
        lock (_gate)
        {
            if (connection.Machine is not { } machine || pong.Id != connection.Ping.Id)
                return;

            var wasReady = machine.Ready;
            machine.Clock.Add(connection.Ping.SentMs, pong.ClockMs, now);
            becameReady = !wasReady && machine.Ready;
            // A new offset in the middle of a song would move the start of the song and the sessions already measured
            if (!_playing || becameReady || Math.Abs(machine.OffsetMs - machine.Clock.OffsetMs) > WrongOffsetMs)
                machine.OffsetMs = machine.Clock.OffsetMs;
        }

        if (becameReady)
            OnRemotesChanged();
    }

    // A remote client only speaks for itself, and never changes the session
    private void HandleMessage(Connection connection, SyncMessage sync)
    {
        double offsetMs;
        lock (_gate)
        {
            if (!connection.Ready)
                return;
            offsetMs = connection.Machine!.OffsetMs;
        }

        SyncMessage accepted;
        if (sync.Status is { } status)
            accepted = new SyncMessage { Status = status with { Cid = connection.Member!.Cid, Problem = Trim(status.Problem) } };
        else if (sync.Opening is { } opening)
            accepted = new SyncMessage { Opening = opening };
        else if (sync.Arrival is { } arrival)
            accepted = new SyncMessage { Arrival = arrival };
        else
            return;

        accepted = (accepted with { SessionId = Trim(sync.SessionId) }).Shift(-offsetMs);
        Received?.Invoke(accepted);
        Forward(accepted, connection);
    }

    private static string Trim(string? text) => text == null ? "" : text.Length <= MaxTextLength ? text : text[..MaxTextLength];

    // ==================== To the remotes ====================

    /// <summary>Sends a message of this computer's clients to every remote client.</summary>
    public void Forward(SyncMessage message) => Forward(message, null);

    private void Forward(SyncMessage message, Connection? from)
    {
        if (message.Arrival != null)
            return; // only for the host

        // Another computer finds the song by its content; the folders of this one are nobody's business
        if (message.Session is { } session)
            message = message with { Session = session with { FilePath = Path.GetFileName(session.FilePath) } };

        List<(Connection Connection, double OffsetMs)> targets;
        lock (_gate)
        {
            if (message.Session is { } current)
                _playing = current.State == SyncPlayState.Playing;
            targets = _connections.Values.Where(c => c != from && c.Ready).Select(c => (c, c.Machine!.OffsetMs)).ToList();
        }

        foreach (var (connection, offsetMs) in targets)
            connection.Session.TrySendJson(new SyncLinkMessage { Message = message.Shift(offsetMs) });
    }

    /// <summary>The clients of this computer; the remote ones get the whole list.</summary>
    public void SetLocals(ulong ownCid, IReadOnlyList<SyncMember> locals)
    {
        lock (_gate)
        {
            _ownCid = ownCid;
            _locals = locals;
        }

        SendMembers();
    }

    private void OnRemotesChanged()
    {
        SendMembers();
        RemotesChanged?.Invoke();
    }

    private void SendMembers()
    {
        SyncMembers members;
        lock (_gate)
            members = new SyncMembers { FromCid = _ownCid, Members = [.. _locals, .. _connections.Values.Where(c => c.Ready).Select(c => c.Member!)] };
        Forward(new SyncMessage { Members = members });
    }

    // ==================== Songs ====================

    public bool IsSendingSongs => _sending != null;

    /// <summary>The songs of the last sending, one entry per computer.</summary>
    public IReadOnlyList<SyncTransfer> Transfers
    {
        get
        {
            lock (_transfers)
                return _transfers.ToList();
        }
    }

    /// <summary>
    /// Sends songs to every connected computer, one copy each; songs a computer already has are not sent again.
    /// The results are in <see cref="Transfers"/>.
    /// </summary>
    public async Task SendSongsAsync(IReadOnlyList<string> paths)
    {
        using var sending = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _sending, sending, null) != null)
            return;

        try
        {
            lock (_transfers)
                _transfers.Clear();
            foreach (var path in paths)
            {
                if (sending.IsCancellationRequested)
                    break;
                await SendSongAsync(path, sending.Token);
            }
        }
        finally
        {
            _sending = null;
        }
    }

    public void CancelSongs()
    {
        try
        {
            _sending?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It just ended
        }
    }

    private async Task SendSongAsync(string path, CancellationToken cancelled)
    {
        var name = Path.GetFileName(path);
        List<(Connection Connection, string To)> targets;
        lock (_gate)
        {
            targets = _connections.Values.Where(c => c.Ready).GroupBy(c => c.Member!.MachineId)
                .Select(g => (g.First(), string.Join(", ", g.Select(c => c.Member!.Name).Order())))
                .ToList();
        }

        byte[]? data = null;
        var problem = "";
        try
        {
            var size = new FileInfo(path).Length;
            if (!SyncSongStore.IsMidiFile(path))
                problem = "not a MIDI file";
            else if (size is 0 or > SyncSongStore.MaxBytes)
                problem = "the file is empty or too big";
            else
                data = await File.ReadAllBytesAsync(path, cancelled);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            problem = "could not read the file on this computer";
        }

        var song = data == null ? null : new SyncSongData(SyncSongStore.GetHash(data), name, data);
        await Task.WhenAll(targets.Select(async target =>
        {
            var index = AddTransfer(new SyncTransfer(name, target.To, SyncSongState.Sending));
            var reply = song == null ? new SyncSongReply("", SyncSongState.Failed, problem) : await SendSongAsync(target.Connection, song, cancelled);
            lock (_transfers)
                _transfers[index] = _transfers[index] with { State = reply.State, Problem = reply.Problem };
        }));
    }

    private int AddTransfer(SyncTransfer transfer)
    {
        lock (_transfers)
        {
            _transfers.Add(transfer);
            return _transfers.Count - 1;
        }
    }

    private static async Task<SyncSongReply> SendSongAsync(Connection connection, SyncSongData song, CancellationToken cancelled)
    {
        try
        {
            var reply = await AskAsync(connection, new SyncLinkMessage { SongOffer = new SyncSongOffer(song.Hash, song.FileName, song.Data.Length) }, song.Hash, cancelled);
            if (reply.State == SyncSongState.Wanted)
                reply = await AskAsync(connection, new SyncLinkMessage { Song = song }, song.Hash, cancelled);
            return reply.State is SyncSongState.Saved or SyncSongState.AlreadyThere or SyncSongState.Failed
                ? reply
                : reply with { State = SyncSongState.Failed, Problem = "unexpected answer" };
        }
        catch (TimeoutException)
        {
            return new SyncSongReply(song.Hash, SyncSongState.Failed, "no answer");
        }
        catch (OperationCanceledException)
        {
            return new SyncSongReply(song.Hash, SyncSongState.Failed, cancelled.IsCancellationRequested ? "cancelled" : "the connection dropped");
        }
    }

    private static async Task<SyncSongReply> AskAsync(Connection connection, SyncLinkMessage message, string hash, CancellationToken cancelled)
    {
        var reply = new TaskCompletionSource<SyncSongReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Replies[hash] = reply;
        try
        {
            if (!connection.Session.IsOpen || !connection.Session.TrySendJson(message))
                throw new OperationCanceledException();
            return await reply.Task.WaitAsync(SongTimeout, cancelled);
        }
        finally
        {
            connection.Replies.TryRemove(hash, out _);
        }
    }

    public void Dispose() => Stop();
}
