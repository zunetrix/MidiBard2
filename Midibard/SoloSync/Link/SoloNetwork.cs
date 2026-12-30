using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Dalamud.Plugin.Services;

using MidiBard.Ipc;
using MidiBard.Playlist;

using ZuneCommon.Peers;

namespace MidiBard.SoloSync.Link;

/// <summary>
/// Who takes part in Solo Sync and how the messages reach them: the clients of this computer over IPC, those of other
/// computers over the connection of the client that shares the session (<see cref="SoloLinkHost"/>). That client passes
/// the messages on, so the host may be another client of the same computer. A client connected to a host of another
/// computer (<see cref="SoloLinkClient"/>) talks only through that connection. Everything here runs on the framework
/// thread, except <see cref="Received"/> and what it says so.
/// </summary>
internal sealed class SoloNetwork : IFrameworkTickable, IDisposable
{
    private readonly Configuration _config;
    private readonly PeerNetwork _peers;
    private readonly IpcProvider _ipc;
    private readonly DatabaseAccessor _database;
    private readonly SoloLinkHost _host;

    private volatile SoloLinkClient? _link;
    // Of the client that shares, or of the host's computer when connected to one
    private volatile SoloMembers? _members;
    private volatile bool _changed = true;
    private bool _wasSharing;

    public SoloNetwork(Configuration config, PeerNetwork peers, IpcProvider ipc, DatabaseAccessor database, SoloLinkHost host)
    {
        _config = config;
        _peers = peers;
        _ipc = ipc;
        _database = database;
        _host = host;
        Songs = new SoloSongStore(() => SongFolder, GetLibraryPaths, path => _database.MidiFileService.LoadMidiFile(path) != null);

        _peers.Changed += OnChanged;
        _host.RemotesChanged += OnChanged;
        _host.Received += OnRemoteMessage;
    }

    private static ulong OwnCid => DalamudApi.PlayerState.ContentId;

    public SoloSongStore Songs { get; }

    /// <summary>Everyone that can take part, this client included; the clients of this computer first.</summary>
    public IReadOnlyList<SoloMember> Roster { get; private set; } = [];

    /// <summary><see cref="Roster"/> changed.</summary>
    public event Action? RosterChanged;

    /// <summary>A message of another client, on this computer's clock. Any thread.</summary>
    public event Action<SoloMessage>? Received;

    /// <summary>This client is about to join or leave a host of another computer: its session ends first.</summary>
    public event Action? LinkChanging;

    /// <summary>The connection to a host of another computer, or null.</summary>
    public SoloLinkClient? Link => _link;

    /// <summary>Why the last host refused this client, which then went back to the clients of its own computer.</summary>
    public string? LinkProblem { get; private set; }

    public SoloMember? Find(ulong cid) => Roster.FirstOrDefault(m => m.Cid == cid);

    public static bool IsRemote(SoloMember member) => member.MachineId != SoloMachine.Id;

    public bool HasRemotes => Roster.Any(IsRemote);

    /// <summary>Where songs of other computers are saved.</summary>
    public string SongFolder => string.IsNullOrWhiteSpace(_config.SoloSyncSongFolder) ? Configuration.DefaultSoloSyncSongFolder : _config.SoloSyncSongFolder;

    // ==================== Connection ====================

    /// <summary>Connects this client to a host of another computer. Returns why it can't, or null.</summary>
    public string? Connect(string invite)
    {
        if (SoloInvite.Parse(invite) is not { } parsed)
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
        _link = new SoloLinkClient(parsed, CreateOwnMember(), () => SyncClock.NowMs, OnHostMessage, AnswerOffer, SaveSong, DalamudApi.PluginLog);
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
        _ipc.SoloSync(new SoloMessage { Join = true });
    }

    /// <summary>
    /// Another client of this computer connects to a host, and this one too. Not when this one shares: the invite may be
    /// its own, and connecting would end the sharing.
    /// </summary>
    public string? Follow(string invite) => _host.IsSharing ? "This client shares its own session." : Connect(invite);

    /// <summary>The other clients of this computer connect too, or disconnect when it is empty.</summary>
    public void ConnectOthers(string invite) => _ipc.SoloSyncLink(invite);

    private void OnLinkDropped()
    {
        _members = null;
        _changed = true;
    }

    // ==================== Messages ====================

    public void Send(SoloMessage message)
    {
        if (_link is { } link)
        {
            link.Send(message);
            return;
        }

        _ipc.SoloSync(message);
        if (_host.IsSharing)
            _host.Forward(message);
    }

    /// <summary>A message of another client of this computer. Any thread.</summary>
    public void ReceiveLocal(SoloMessage message)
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
    private void OnRemoteMessage(SoloMessage message)
    {
        Received?.Invoke(message);
        _ipc.SoloSync(message);
    }

    // The host this client is connected to
    private void OnHostMessage(SoloMessage message)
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

    private SoloSongReply AnswerOffer(SoloSongOffer offer)
        => Songs.Find(offer.Hash, offer.FileName, offer.Size) != null ? new SoloSongReply(offer.Hash, SoloSongState.AlreadyThere)
            : _config.SoloSyncReceiveSongs ? new SoloSongReply(offer.Hash, SoloSongState.Wanted)
            : new SoloSongReply(offer.Hash, SoloSongState.Failed, "this computer does not accept songs");

    private SoloSongReply SaveSong(SoloSongData song)
        => _config.SoloSyncReceiveSongs
            ? Songs.Save(song)
            : new SoloSongReply(song.Hash, SoloSongState.Failed, "this computer does not accept songs");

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
                _ipc.SoloSync(new SoloMessage { Members = new SoloMembers { FromCid = OwnCid } });
        }

        if (!_changed)
            return;
        _changed = false;

        var locals = _peers.Peers.Where(p => p.IsOnline)
            .Select(p => new SoloMember { Cid = p.ContentId, Name = p.Name, JobId = p.Presence.ClassJobId, MachineId = SoloMachine.Id })
            .ToList();
        // With client sync off there are no peers, not even this one
        if (OwnCid != 0 && locals.All(m => m.Cid != OwnCid))
            locals.Add(CreateOwnMember());

        IReadOnlyList<SoloMember> roster;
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
            _ipc.SoloSync(new SoloMessage { Members = new SoloMembers { FromCid = OwnCid, Members = remotes } });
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

    private static SoloMember CreateOwnMember() => new()
    {
        Cid = OwnCid,
        Name = DalamudApi.PlayerState.CharacterName,
        JobId = DalamudApi.PlayerState.ClassJob.RowId,
        MachineId = SoloMachine.Id,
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
