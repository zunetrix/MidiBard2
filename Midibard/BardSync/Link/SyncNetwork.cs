using System;
using System.Collections.Generic;
using System.Linq;

using Dalamud.Plugin.Services;

using MidiBard.Ipc;

using ZuneCommon.Peers;

namespace MidiBard.BardSync.Link;

/// <summary>
/// Who takes part in Bard Sync and how the messages reach them: the clients of this computer over IPC, those of other
/// computers over the connection of the client that shares the session (<see cref="SyncLinkHost"/>). That client passes
/// the messages on, so the host may be another client of the same computer. A client connected to a host of another
/// computer (<see cref="SyncLinkClient"/>) talks only through that connection. Everything here runs on the framework
/// thread, except <see cref="Received"/> and what it says so.
/// </summary>
internal sealed class SyncNetwork : IFrameworkTickable, IDisposable
{
    private readonly Configuration _config;
    private readonly PeerNetwork _peers;
    private readonly IpcProvider _ipc;
    private readonly DatabaseAccessor _database;
    private readonly SyncLinkHost _host;

    private volatile SyncLinkClient? _link;
    // Of the client that shares, or of the host's computer when connected to one
    private volatile SyncMembers? _members;
    private volatile bool _changed = true;
    private bool _wasSharing;

    public SyncNetwork(Configuration config, PeerNetwork peers, IpcProvider ipc, DatabaseAccessor database, SyncLinkHost host)
    {
        _config = config;
        _peers = peers;
        _ipc = ipc;
        _database = database;
        _host = host;
        Songs = new SyncSongStore(() => SongFolder, GetLibraryPaths, path => _database.MidiFileService.LoadMidiFile(path) != null);

        _peers.Changed += OnChanged;
        _host.RemotesChanged += OnChanged;
        _host.Received += OnRemoteMessage;
    }

    private static ulong OwnCid => DalamudApi.PlayerState.ContentId;

    public SyncSongStore Songs { get; }

    /// <summary>Everyone that can take part, this client included; the clients of this computer first.</summary>
    public IReadOnlyList<SyncMember> Roster { get; private set; } = [];

    /// <summary><see cref="Roster"/> changed.</summary>
    public event Action? RosterChanged;

    /// <summary>A message of another client, on this computer's clock. Any thread.</summary>
    public event Action<SyncMessage>? Received;

    /// <summary>This client is about to join or leave a host of another computer: its session ends first.</summary>
    public event Action? LinkChanging;

    /// <summary>The connection to a host of another computer, or null.</summary>
    public SyncLinkClient? Link => _link;

    /// <summary>Why the last host refused this client, which then went back to the clients of its own computer.</summary>
    public string? LinkProblem { get; private set; }

    public SyncMember? Find(ulong cid) => Roster.FirstOrDefault(m => m.Cid == cid);

    public static bool IsRemote(SyncMember member) => member.MachineId != SyncMachine.Id;

    public bool HasRemotes => Roster.Any(IsRemote);

    /// <summary>Where songs of other computers are saved.</summary>
    public string SongFolder => string.IsNullOrWhiteSpace(_config.BardSyncSongFolder) ? Configuration.DefaultBardSyncSongFolder : _config.BardSyncSongFolder;

    // ==================== Connection ====================

    /// <summary>Connects this client to a host of another computer. Returns why it can't, or null.</summary>
    public string? Connect(string invite)
    {
        if (SyncInvite.Parse(invite) is not { } parsed)
            return "This is not an invite: paste the whole text the host copied.";
        if (OwnCid == 0)
            return "Log in first.";
        if (_link is { Refusal: null } link && link.Invite == parsed)
            return null;

        Disconnect();
        LinkChanging?.Invoke();
        _host.Stop();
        _members = null;
        LinkProblem = null;
        _link = new SyncLinkClient(parsed, CreateOwnMember(), () => SyncClock.NowMs, OnHostMessage, AnswerOffer, SaveSong, DalamudApi.PluginLog);
        _link.Disconnected += OnLinkDropped;
        _changed = true;
        return null;
    }

    public void Disconnect()
    {
        if (_link is not { } link)
            return;
        LinkChanging?.Invoke();
        link.Disconnected -= OnLinkDropped;
        _link = null;
        _members = null;
        link.Dispose();
        _changed = true;
        // It ignored the clients of this computer until now
        _ipc.BardSync(new SyncMessage { Join = true });
    }

    /// <summary>
    /// Another client of this computer connects to a host, and this one too. Not when this one shares: the invite may be
    /// its own, and connecting would end the sharing.
    /// </summary>
    public string? Follow(string invite) => _host.IsSharing ? "This client shares its own session." : Connect(invite);

    /// <summary>The other clients of this computer connect too, or disconnect when it is empty.</summary>
    public void ConnectOthers(string invite) => _ipc.BardSyncLink(invite);

    private void OnLinkDropped()
    {
        _members = null;
        _changed = true;
    }

    // ==================== Messages ====================

    public void Send(SyncMessage message)
    {
        if (_link is { } link)
        {
            link.Send(message);
            return;
        }

        _ipc.BardSync(message);
        if (_host.IsSharing)
            _host.Forward(message);
    }

    /// <summary>A message of another client of this computer. Any thread.</summary>
    public void ReceiveLocal(SyncMessage message)
    {
        if (_link != null)
            return;

        if (message.Members is { } members)
        {
            // An empty list ends the sharing of its sender only
            if (members.Members.Count > 0 || members.FromCid == _members?.FromCid)
                _members = members;
            _changed = true;
            return;
        }

        Received?.Invoke(message);
        if (message.Join)
            _changed = true; // the client that shares tells the remote ones too
        else if (_host.IsSharing)
            _host.Forward(message);
    }

    // A remote client connected to this one
    private void OnRemoteMessage(SyncMessage message)
    {
        Received?.Invoke(message);
        _ipc.BardSync(message);
    }

    // The host this client is connected to
    private void OnHostMessage(SyncMessage message)
    {
        if (message.Members is { } members)
        {
            _members = members;
            _changed = true;
        }
        else
        {
            Received?.Invoke(message);
        }
    }

    private SyncSongReply AnswerOffer(SyncSongOffer offer)
        => Songs.Find(offer.Hash, offer.FileName, offer.Size) != null ? new SyncSongReply(offer.Hash, SyncSongState.AlreadyThere)
            : _config.BardSyncReceiveSongs ? new SyncSongReply(offer.Hash, SyncSongState.Wanted)
            : new SyncSongReply(offer.Hash, SyncSongState.Failed, "this computer does not accept songs");

    private SyncSongReply SaveSong(SyncSongData song)
        => _config.BardSyncReceiveSongs
            ? Songs.Save(song)
            : new SyncSongReply(song.Hash, SyncSongState.Failed, "this computer does not accept songs");

    private IEnumerable<string> GetLibraryPaths()
        => _database.IsAvailable ? _database.SongRepository.GetAllSongsAsync().GetAwaiter().GetResult().Select(s => s.FilePath) : [];

    // ==================== Roster ====================

    public void Tick(IFramework framework)
    {
        _link?.Check();
        // A refused connection is over: keeping it would leave this client out of the local sessions too
        if (_link?.Refusal is { } refusal)
        {
            Disconnect();
            LinkProblem = refusal;
        }

        if (_wasSharing != _host.IsSharing)
        {
            _wasSharing = _host.IsSharing;
            _changed = true;
            if (!_wasSharing)
                _ipc.BardSync(new SyncMessage { Members = new SyncMembers { FromCid = OwnCid } });
        }

        if (!_changed)
            return;
        _changed = false;

        var locals = _peers.Peers.Where(p => p.IsOnline)
            .Select(p => new SyncMember { Cid = p.ContentId, Name = p.Name, JobId = p.Presence.ClassJobId, MachineId = SyncMachine.Id })
            .ToList();
        // With client sync off there are no peers, not even this one
        if (OwnCid != 0 && locals.All(m => m.Cid != OwnCid))
            locals.Add(CreateOwnMember());

        IReadOnlyList<SyncMember> roster;
        if (_link is { } link)
        {
            var own = locals.Where(m => m.Cid == OwnCid).ToList();
            if (own.Count > 0)
                link.Update(own[0]);
            roster = [.. own, .. (_members?.Members ?? []).Where(m => m.Cid != OwnCid)];
        }
        else if (_host.IsSharing)
        {
            _host.SetLocals(OwnCid, locals);
            var remotes = _host.Remotes.Where(r => r.Ready).Select(r => r.Member).ToList();
            _ipc.BardSync(new SyncMessage { Members = new SyncMembers { FromCid = OwnCid, Members = remotes } });
            roster = [.. locals, .. remotes];
        }
        else
        {
            if (_members?.FromCid is { } from && locals.All(m => m.Cid != from))
                _members = null;
            roster = [.. locals, .. (_members?.Members ?? []).Where(IsRemote)];
        }

        if (roster.SequenceEqual(Roster))
            return;
        Roster = roster;
        RosterChanged?.Invoke();
    }

    private static SyncMember CreateOwnMember() => new()
    {
        Cid = OwnCid,
        Name = DalamudApi.PlayerState.CharacterName,
        JobId = DalamudApi.PlayerState.ClassJob.RowId,
        MachineId = SyncMachine.Id,
    };

    private void OnChanged() => _changed = true;

    public void Dispose()
    {
        _peers.Changed -= OnChanged;
        _host.RemotesChanged -= OnChanged;
        _host.Received -= OnRemoteMessage;
        _link?.Dispose();
        _host.Dispose();
    }
}
