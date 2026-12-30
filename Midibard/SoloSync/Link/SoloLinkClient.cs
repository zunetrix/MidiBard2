using System;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Tasks;

using Dalamud.Plugin.Services;

using ZuneCommon.Web.WebSockets;

namespace MidiBard.SoloSync.Link;

/// <summary>
/// Remote side of the connection between computers (<see cref="SoloLinkHost"/>): keeps this client connected to the
/// host's invite until it is disposed or refused.
/// </summary>
internal sealed class SoloLinkClient : IDisposable
{
    /// <summary>The host pings every 2 s: silent for this long, the connection is dead.</summary>
    private const double SilenceMs = 15000;

    private readonly Func<double> _clock;
    private readonly Func<SoloSongOffer, SoloSongReply> _onOffer;
    private readonly Func<SoloSongData, SoloSongReply> _onSong;
    private readonly Action<SoloMessage> _onMessage;
    private readonly ReconnectingWebSocketClient _socket;
    private readonly object _gate = new();
    private SoloMember _member;
    private double _heardMs;

    // The last attempt: only the socket tells what the server answered
    private volatile ClientWebSocket? _attempt;

    /// <param name="member">This client; see <see cref="Update"/>.</param>
    /// <param name="onMessage">A message of the session, on this computer's clock. Thread pool.</param>
    /// <param name="onOffer">Answers whether a song is wanted. Thread pool.</param>
    /// <param name="onSong">Saves a song. Thread pool.</param>
    public SoloLinkClient(
        SoloInvite invite, SoloMember member, Func<double> clock, Action<SoloMessage> onMessage,
        Func<SoloSongOffer, SoloSongReply> onOffer, Func<SoloSongData, SoloSongReply> onSong, IPluginLog? log = null)
    {
        Invite = invite;
        _member = member;
        _clock = clock;
        _onMessage = onMessage;
        _onOffer = onOffer;
        _onSong = onSong;
        _socket = new ReconnectingWebSocketClient(
            ReconnectingWebSocketClient.BuildUrl(invite.Address, SoloLinkHost.Route),
            HandleAsync,
            new ReconnectingWebSocketClientOptions
            {
                Configure = socket =>
                {
                    socket.Options.CollectHttpResponseDetails = true;
                    _attempt = socket;
                    socket.Options.SetRequestHeader("Authorization", $"Bearer {invite.Key}");
                    return Task.CompletedTask;
                },
                // A song travels as base64 in one message
                Session = new WebSocketSessionOptions { MaxMessageBytes = SoloSongStore.MaxBytes * 3 / 2 },
                Log = log,
                LogName = "SoloSync",
            });
        _socket.Connected += session =>
        {
            lock (_gate)
            {
                _heardMs = _clock();
                session.TrySendJson(new SoloLinkMessage { Hello = new SoloHello { Member = _member } });
            }
        };
        _socket.Disconnected += _ => Disconnected?.Invoke();
        _socket.Start();
    }

    public SoloInvite Invite { get; }

    public bool IsConnected => Refusal == null && _socket.IsConnected;

    public string StatusText => Refusal ?? (!IsConnected && Answer is not (0 or HttpStatusCode.SwitchingProtocols)
        ? $"The host's address answers with error {(int)Answer}: its tunnel or server may be off. Trying again..."
        // No answer at all: the name is unknown (a tunnel that just started, restarted or failed) or nothing listens
        : !IsConnected && _socket.StatusMessage.StartsWith("Reconnecting", StringComparison.Ordinal)
            ? "Could not reach the host's address: its tunnel may be off, still starting or have a new address. Trying again..."
            : _socket.StatusMessage);

    private HttpStatusCode Answer => _attempt?.HttpStatusCode ?? 0;

    /// <summary>Why the host does not take this client, or null. It does not try again.</summary>
    public string? Refusal { get; private set; }

    /// <summary>The connection dropped; it is tried again unless refused. Thread pool.</summary>
    public event Action? Disconnected;

    /// <summary>Tells the host when this client changed (its job).</summary>
    public void Update(SoloMember member)
    {
        lock (_gate)
        {
            if (member == _member)
                return;
            _member = member;
            _socket.Session?.TrySendJson(new SoloLinkMessage { Hello = new SoloHello { Member = member } });
        }
    }

    public void Send(SoloMessage message) => _socket.Session?.TrySendJson(new SoloLinkMessage { Solo = message });

    /// <summary>Call now and then: drops a dead connection, and gives up when the invite stopped working.</summary>
    public void Check()
    {
        if (Refusal != null)
            return;

        if (!_socket.IsConnected && Answer == HttpStatusCode.Unauthorized)
        {
            Refuse("The invite is not valid any more: ask the host for a new one.");
            return;
        }

        bool dead;
        lock (_gate)
            dead = _clock() - _heardMs > SilenceMs;
        if (dead && _socket.Session is { IsOpen: true } session)
            session.Abort();
    }

    private Task HandleAsync(WebSocketSession session, WebSocketMessage message)
    {
        // The time first: it is what the pings are for
        var now = _clock();
        lock (_gate)
            _heardMs = now;
        if (!message.IsText || message.ReadJson<SoloLinkMessage>() is not { } link)
            return Task.CompletedTask;

        if (link.Ping is { } ping)
            session.TrySendJson(new SoloLinkMessage { Pong = new SoloPong(ping.Id, now) });
        else if (link.Solo is { } solo)
            _onMessage(solo);
        else if (link.Refused is { } reason)
            Refuse(reason);
        // Reading the disk must not hold the pings
        else if (link.SongOffer is { } offer)
            _ = Task.Run(() => Reply(session, offer.Hash, () => _onOffer(offer)));
        else if (link.Song is { } song)
            _ = Task.Run(() => Reply(session, song.Hash, () => _onSong(song)));
        return Task.CompletedTask;
    }

    private static void Reply(WebSocketSession session, string hash, Func<SoloSongReply> answer)
    {
        SoloSongReply reply;
        try
        {
            reply = answer();
        }
        catch (Exception)
        {
            reply = new SoloSongReply(hash, SoloSongState.Failed, "error on the other computer");
        }

        session.TrySendJson(new SoloLinkMessage { SongReply = reply });
    }

    private void Refuse(string reason)
    {
        Refusal = reason;
        // Not from here: this may be the connection's own thread
        _ = Task.Run(_socket.Dispose);
    }

    public void Dispose() => _socket.Dispose();
}
