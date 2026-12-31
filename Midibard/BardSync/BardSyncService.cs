using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Plugin.Services;

using MidiBard.BardSync.Diagnostics;
using MidiBard.BardSync.Link;
using MidiBard.Control;
using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.LiveInput;
using MidiBard.Managers;
using MidiBard.Playlist;
using MidiBard.Structs;
using MidiBard.Util;

namespace MidiBard.BardSync;

/// <summary>
/// Many clients playing one song solo, in sync. The host publishes the session (song, who plays what, start instant);
/// every client loads the song itself, equips and plays its own part. While it plays, the clients measure how late each
/// performer's packets arrive and the host tells the performers where to place their notes (<see cref="SyncTiming"/>).
/// Separate from the normal playback, the playlist and the ensemble. Everything here runs on the framework thread,
/// except <see cref="Receive"/>, the packet observer and the notes themselves (<see cref="OnDeviceTick"/>).
/// </summary>
internal sealed class BardSyncService : IFrameworkTickable, ISyncOutput, IDisposable
{
    /// <summary>From the play button to the first note: the message arrives and every client gets ready.</summary>
    private const double LeadMs = 1000;

    /// <summary>More time for the message when it goes to other computers.</summary>
    private const double RemoteLeadMs = 1000;

    /// <summary>More time after a stop, when the bards take their instruments again (0.43-0.66 s in the logs).</summary>
    private const double EquipLeadMs = 1000;

    /// <summary>The song stops this long after its last note, when the last packets were heard.</summary>
    private const double TailMs = 2500;

    /// <summary>While playing, an instrument that could not be equipped is tried again after this.</summary>
    private const double SwitchRetryMs = 3000;

    /// <summary>A performer whose session is still not measured after this asks again.</summary>
    private const double AskAgainMs = 2000;

    /// <summary>A bard that starts again rests this long after its last packet: then nothing of it is left to play anywhere.</summary>
    private const double RestAfterCloseMs = SyncArrivalWatch.DrainedMs - SyncGridTracker.PacketPeriodMs + 200;

    /// <summary>The rest ends anyway after this (keys pressed by hand keep the session open).</summary>
    private const double MaxRestMs = 8000;

    /// <summary>A missing song is looked for again after this: the host may have sent it.</summary>
    private static readonly TimeSpan MissingSongRetry = TimeSpan.FromSeconds(2);

    private readonly Configuration _config;
    private readonly BardPlayDevice _device;
    private readonly PlaybackSession _playback;
    private readonly EnsembleTiming _timing;
    private readonly LiveSessionState _live;
    private readonly InstrumentSwitcher _instruments;
    private readonly DatabaseAccessor _database;
    private readonly BardSyncMonitor _monitor;
    private readonly SyncTestRunner _tests;
    private readonly BardSyncState _state;
    private readonly SyncNetwork _network;

    private readonly ConcurrentQueue<SyncMessage> _inbox = new();
    private readonly SyncArrivalWatch _watch = new();
    private readonly SyncAnchorBook _anchors = new();
    private readonly SyncPartPlayer _player;
    private readonly SyncSongPost _songPost = new();

    private readonly Dictionary<ulong, SyncBardStatus> _bards = [];
    private SyncBardStatus? _sentStatus;
    private volatile Preparation? _preparation;
    private volatile SyncAnchor? _anchor;
    private int _openedSession;

    // This bard starts a new send session: it presses nothing until the one open now is over
    private volatile bool _resting;
    private double _restStartMs;
    private double _restClosedMs;
    private double _askAgainMs;
    private bool _rosterChanged;

    // An instrument change is running: no key is pressed until it ends
    private volatile bool _switching;
    private double _nextSwitchMs;
    private int _putAwayId;
    private int? _lastSwitchMs;

    // The session this client left by hand, until the host prepares it again
    private (string Id, int LoadId) _left;

    // Read by the ticker thread
    private volatile SyncSession? _session;

    /// <summary>The part of this client: loading, then ready or with a problem.</summary>
    private sealed class Preparation(string key)
    {
        public string Key { get; } = key;
        public volatile SyncPart? Part;
        public volatile string? Problem;
        public volatile bool MissingSong;
        public bool Started { get; set; }

        /// <summary>The instrument asked for last: while the song is stopped it is asked for only once.</summary>
        public uint Equipped { get; set; }
    }

    public BardSyncService(
        Configuration config, BardPlayDevice device, PlaybackSession playback, EnsembleTiming timing, LiveSessionState live,
        InstrumentSwitcher instruments, DatabaseAccessor database, BardSyncMonitor monitor, SyncTestRunner tests, BardSyncState state,
        SyncNetwork network)
    {
        _config = config;
        _device = device;
        _playback = playback;
        _timing = timing;
        _live = live;
        _instruments = instruments;
        _database = database;
        _monitor = monitor;
        _tests = tests;
        _state = state;
        _network = network;
        _player = new SyncPartPlayer(this);

        _device.Ticked += OnDeviceTick;
        _monitor.PacketReceived += _watch.Observe;
        _network.RosterChanged += OnRosterChanged;
        _network.Received += _inbox.Enqueue;
        _network.LinkChanging += OnLinkChanging;
    }

    private static ulong OwnCid => DalamudApi.PlayerState.ContentId;

    /// <summary>The session this client is in, or null.</summary>
    public SyncSession? Session => _session;

    public bool IsHost => _session is { } session && session.HostCid == OwnCid;

    /// <summary>The song, on the host.</summary>
    public SyncScore? Score { get; private set; }

    /// <summary>What each client said last.</summary>
    public IReadOnlyDictionary<ulong, SyncBardStatus> Bards => _bards;

    /// <summary>Why the packets can't be measured on this game version, or null.</summary>
    public string? MonitorProblem => _monitor.Problem;

    /// <summary>Where the song is, in played time.</summary>
    public double PositionMs => _session switch
    {
        null => 0,
        { State: SyncPlayState.Playing } playing => Math.Max(playing.PositionMs, SyncClock.NowMs - playing.TimeZeroMs),
        var stopped => stopped.PositionMs,
    };

    // ==================== Host ====================

    /// <summary>Starts a session with a song, or changes the song of the one hosted here. Returns why it can't, or null.</summary>
    public async Task<string?> HostAsync(string filePath)
    {
        if (_session != null && !IsHost)
            return "Another client hosts a session: leave it first.";
        if (_network.Link != null)
            return "Connected to a host of another computer: disconnect first.";
        if (OwnCid == 0)
            return "Log in first.";
        if (_tests.Current != null)
            return "A Bard Sync test is running.";
        if (GetBusyReason() is { } busy)
            return $"Stop first: {busy}.";

        var settings = _session?.Settings ?? new SyncSongSettings();
        settings = settings with
        {
            AntiStack = _config.AntiStackType,
            Align = _config.AlignMidi,
            AlignOffset = _config.AlignMidiStartOffset,
            // With instrument names in the tracks, the transpose comes from the names too
            Transpose = _config.bmpTrackNames ? 0 : _config.TransposeGlobal,
            AdaptOutOfRange = _config.AdaptNotesOOR,
            Speed = _config.PlaySpeed,
        };

        // Back on the framework thread before any state changes
        var (score, hash, size) = await Task.Run(() => (LoadScore(filePath, settings), GetSongHash(filePath, out var length), length));
        return await DalamudApi.Framework.RunOnFrameworkThread(() =>
        {
            if (score == null || hash == null)
                return "Could not read this file.";
            if (_session != null && !IsHost)
                return "Another client started a session.";
            if (_network.Link != null)
                return "Connected to a host of another computer: disconnect first.";

            Score = score;
            _songPost.Reset();
            Publish((_session ?? new SyncSession { Id = Guid.NewGuid().ToString("N"), HostCid = OwnCid }) with
            {
                FilePath = filePath,
                SongHash = hash,
                SongSize = size,
                Settings = settings,
                Tracks = CreateTracks(score),
                // The same song again: every client loads and equips again, even when nothing changed
                LoadId = (_session?.LoadId ?? 0) + (_session?.FilePath == filePath ? 1 : 0),
                State = SyncPlayState.Stopped,
                PositionMs = 0,
                PutAwayId = 0,
            });
            return null;
        });
    }

    /// <summary>Changes who plays a track, or how. While playing, only the bards that change stop and join in again.</summary>
    public void SetTrack(SyncTrack track)
    {
        if (IsHost)
            Publish(_session! with { Tracks = _session.Tracks.Select(t => t.Index == track.Index ? track : t).ToList() });
    }

    /// <summary>Whether the last assignment came from the track assignment rules.</summary>
    public bool AssignedByRules { get; private set; }

    /// <summary>Assigns every track again, over the changes made by hand (e.g. after more clients logged in).</summary>
    public void AssignAgain()
    {
        if (!IsHost || Score is not { } score)
            return;
        var cids = AssignTracks(score);
        Publish(_session! with { Tracks = _session.Tracks.Select(t => t with { Cid = cids[t.Index] }).ToList() });
    }

    /// <summary>Changes the options that need no new reading of the song by the host. Not while playing.</summary>
    public void SetOptions(SyncSongSettings settings)
    {
        if (CanEdit)
            Publish(_session! with { Settings = settings });
    }

    /// <summary>Every client loads and equips again (someone was not ready, or changed the instrument by hand).</summary>
    public void PrepareAgain()
    {
        if (CanEdit)
            Publish(_session! with { LoadId = _session.LoadId + 1, PutAwayId = 0 });
    }

    /// <summary>Every client puts its instrument away; they take it again when the song plays or is prepared.</summary>
    public void UnequipAll()
    {
        if (CanEdit)
            Publish(_session! with { PutAwayId = _session.Epoch + 1 });
    }

    public bool CanEdit => IsHost && _session!.State != SyncPlayState.Playing;

    /// <summary>Plays from the current position. Clients still loading join in when they are ready.</summary>
    public void Play()
    {
        if (!CanEdit)
            return;
        var position = _session!.PositionMs < (Score?.DurationMs ?? 0) ? _session.PositionMs : 0;
        PlayFrom(position, _session.Settings.LeadIn);
    }

    public void Pause()
    {
        if (IsHost && _session!.State == SyncPlayState.Playing)
            Publish(_session with { State = SyncPlayState.Paused, PositionMs = Math.Max(0, PositionMs) });
    }

    /// <summary>Stops, goes back to the start and every bard puts its instrument away. Also when the song ends.</summary>
    public void Stop()
    {
        if (!IsHost)
            return;
        _songPost.Reset();
        Publish(_session! with { State = SyncPlayState.Stopped, PositionMs = 0, PutAwayId = _session.Epoch + 1 });
    }

    public void Seek(double positionMs)
    {
        if (!IsHost)
            return;
        positionMs = Math.Clamp(positionMs, 0, Score?.DurationMs ?? 0);
        if (_session!.State == SyncPlayState.Playing)
            PlayFrom(positionMs, SyncLeadInKind.Off); // the sessions are still open
        else
            Publish(_session with { State = SyncPlayState.Paused, PositionMs = positionMs });
    }

    /// <summary>The host ends the session for everyone; another client only leaves it.</summary>
    public void Leave()
    {
        if (_session is not { } session)
            return;
        if (IsHost)
            Send(new SyncMessage { Session = session with { Epoch = session.Epoch + 1, State = SyncPlayState.Closed } });
        else
            _left = (session.Id, session.LoadId);
        LeaveLocal();
    }

    private void PlayFrom(double positionMs, SyncLeadInKind leadIn)
    {
        var now = SyncClock.NowMs;
        var leadInEnd = Score?.GetFirstNoteMs(_session!.Tracks, positionMs) ?? positionMs;
        // A silence at the start already has room for the lead-in
        var leadInWait = Math.Max(0, SyncLeadIn.GetDurationMs(leadIn) - (leadInEnd - positionMs));
        var timeZero = _anchors.Start(now + LeadMs + (_network.HasRemotes ? RemoteLeadMs : 0) + (_session!.PutAwayId != 0 ? EquipLeadMs : 0) + leadInWait - positionMs, entity => entity == _monitor.LocalEntityId
            ? _monitor.Grid.GetSessionStartMs(now) != null
            : _watch.IsOpen(entity, now));
        Publish(_session! with { State = SyncPlayState.Playing, PositionMs = positionMs, TimeZeroMs = timeZero, LeadIn = leadIn, LeadInEndMs = leadInEnd, PutAwayId = 0 });
    }

    // Only the host, so the song is posted once. The option is read when the post is due: turned on later, it is for the next song
    private void PostSong(SyncSession session, double now)
    {
        if (_songPost.IsDue(session, now, _config.PostSong.DelayBeforeSend * 1000) && _config.PostSong.Enabled)
            _ = PostSongAsync(session.FilePath, TimeSpan.FromMilliseconds(Score?.DurationMs ?? 0));
    }

    private async Task PostSongAsync(string filePath, TimeSpan duration)
    {
        Song? song = null;
        try
        {
            song = await _database.SongRepository.GetByFilePathWithTagsAsync(filePath);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Warning(e, "[BardSync] could not read the song from the library, its file name is posted");
        }

        // The song may not be in the library
        song ??= new Song { FilePath = filePath, Name = Path.GetFileNameWithoutExtension(filePath), Duration = duration };
        var text = song.FormatForPost(_config.PostSong);
        if (!string.IsNullOrWhiteSpace(text))
            Chat.SendMessage($"{_config.PostSong.ChatTarget.ToChatCommand()}{text}");
    }

    private void Publish(SyncSession session)
    {
        session = session with { Epoch = session.Epoch + 1 };
        Send(new SyncMessage { Session = session });
        Apply(session);
    }

    private IReadOnlyList<SyncTrack> CreateTracks(SyncScore score)
    {
        var cids = AssignTracks(score);
        return score.Tracks.Select(track => new SyncTrack
        {
            Index = track.Index,
            Cid = cids[track.Index],
            Instrument = track.Info.InstrumentIdFromTrackName(_config.DefaultInstrumentId, _config.ForceDefaultInstrument) ?? 0,
            Transpose = _config.bmpTrackNames ? track.Info.TransposeFromTrackName : 0,
        }).ToList();
    }

    // The track assignment rules when they are on (only read, never changed), else one track per bard in order
    private ulong[] AssignTracks(SyncScore score)
    {
        var cids = new ulong[score.Tracks.Count];
        var online = _network.Roster;
        if (_config.TrackAssignment.Enabled)
        {
            var present = online.Select(m => m.Cid).ToHashSet();
            var tracks = score.Tracks.Select(t => new DbTrack { Index = t.Index, Name = t.Name }).ToList();
            MidiFileConfigManager.ApplyRules(tracks, _config.EnsembleMemberConfigs, _config.TrackAssignment, present.Contains, cids);
        }

        AssignedByRules = cids.Any(cid => cid != 0);
        if (AssignedByRules)
            return cids;

        var bards = online
            .Where(p => p.JobId == PlaybackControlAvailability.BardClassJobId)
            // The host comes last: with a client to spare, it is the one that listens
            .OrderBy(p => p.Cid == OwnCid)
            .Select(p => p.Cid);
        foreach (var (cid, i) in bards.Take(cids.Length).Select((cid, i) => (cid, i)))
            cids[i] = cid;
        return cids;
    }

    // ==================== Messages ====================

    private void Send(SyncMessage message) => _network.Send(message with { SessionId = message.Session?.Id ?? _session?.Id ?? "" });

    private void Handle(SyncMessage message, double now)
    {
        if (message.Join)
        {
            _rosterChanged = true;
            return;
        }

        if (message.Session is { } session)
        {
            HandleSession(session);
            return;
        }

        if (_session is not { } current || message.SessionId != current.Id)
            return;

        if (message.Status is { } status)
            _bards[status.Cid] = status;
        if (message.Opening is { } opening)
        {
            _watch.Expect(opening);
            _anchors.Expect(opening);
        }

        if (message.Arrival is { } arrival && IsHost)
            _anchors.Observe(arrival, now);
        if (message.Anchor is { } anchor)
            ApplyAnchor(anchor);
    }

    private void HandleSession(SyncSession session)
    {
        if (_session is { } current && current.Id != session.Id)
        {
            if (session.State != SyncPlayState.Closed)
                DalamudApi.PluginLog.Warning("[BardSync] another session was ignored: this client is already in one");
            return;
        }

        if (_session is { } same && session.Epoch <= same.Epoch)
            return;
        if (session.State == SyncPlayState.Closed)
            LeaveLocal();
        else if (_left != (session.Id, session.LoadId))
            Apply(session);
    }

    // ==================== This client ====================

    private void Apply(SyncSession session)
    {
        if (_session?.Id != session.Id)
        {
            _bards.Clear();
            _sentStatus = null;
            _watch.Reset();
        }

        var part = session.GetPart(OwnCid);
        var key = $"{session.Id}/{session.LoadId}/{session.FilePath}/{session.SongHash}/{session.Settings}/{string.Join('/', part)}";

        // As in normal play, every client shows the song it loads in its own chat; not again when it only equips again
        if (_config.showNowPlayingInfo && (_session?.Id != session.Id || _session.FilePath != session.FilePath))
            Chat.Print($"Now Playing: {Path.GetFileNameWithoutExtension(session.FilePath)}");

        // Someone else's track changed during the song: this client goes on
        var goesOn = _preparation?.Key == key && _session is { State: SyncPlayState.Playing } playing
            && session.State == SyncPlayState.Playing && playing.TimeZeroMs == session.TimeZeroMs;
        // The device tick must not play the old notes with the new start
        if (!goesOn)
            _player.Stop();
        // The instrument taken just before the stop can be asked for again at once
        if (session.PutAwayId != 0)
            _nextSwitchMs = 0;
        _session = session;
        _state.IsActive = true;
        if (!_monitor.Tracking)
            _monitor.Tracking = true;
        _monitor.Note(SyncEventKind.Session, -1, Text($"{session.State} zero={session.TimeZeroMs:0.0} position={session.PositionMs:0} tracks={string.Join(',', part.Select(t => t.Index + 1))} song={session.SongHash}"));

        if (_preparation?.Key != key)
        {
            var preparation = new Preparation(key);
            _preparation = preparation;
            _player.Reset();
            _lastSwitchMs = null;
            _ = PrepareAsync(preparation, session, part);
        }

        if (!goesOn && _preparation is { } ready)
            ready.Started = false;
    }

    private async Task PrepareAsync(Preparation preparation, SyncSession session, IReadOnlyList<SyncTrack> part)
    {
        try
        {
            if (part.Count == 0)
            {
                preparation.Part = SyncPart.Empty;
                return;
            }

            if (GetBusyReason() is { } busy)
                preparation.Problem = $"Busy: {busy}";
            else if (!PlaybackControlAvailability.GetPlayerSnapshot().CanPerform)
                preparation.Problem = "Not a bard";
            else if (part.All(t => t.Instrument == 0))
                preparation.Problem = "No instrument chosen";
            if (preparation.Problem != null)
                return;

            string? path = session.FilePath;
            if (_network.Link != null)
            {
                // Only by its content: a path from another computer means nothing here
                while ((path = await Task.Run(() => _network.Songs.Find(session.SongHash, session.FilePath, session.SongSize))) == null)
                {
                    preparation.Problem = "Does not have this song";
                    preparation.MissingSong = true;
                    await Task.Delay(MissingSongRetry);
                    if (_preparation != preparation)
                        return;
                }

                preparation.MissingSong = false;
                preparation.Problem = null;
            }

            preparation.Part = await Task.Run(() => LoadScore(path, session.Settings)
                ?.Compile(part, (instrument, key) => _timing.GetCompensation((int)instrument, key)));
            if (preparation.Part == null)
                preparation.Problem = "Could not read the song file";
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[BardSync] could not prepare the song");
            preparation.Problem = e.Message;
        }
    }

    private static string? GetSongHash(string filePath, out long size)
    {
        size = 0;
        try
        {
            var data = File.ReadAllBytes(filePath);
            size = data.Length;
            return SyncSongStore.GetHash(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private SyncScore? LoadScore(string filePath, SyncSongSettings settings)
    {
        try
        {
            return File.Exists(filePath) && _database.MidiFileService.LoadMidiFile(filePath) is { } file ? new SyncScore(file, settings) : null;
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[BardSync] could not read the song");
            return null;
        }
    }

    private string? GetBusyReason()
        => _timing.IsRunning ? "an ensemble is running"
            : _live.IsActive ? "Live Perform is on"
            : _playback.IsRunning ? "a song is playing"
            : null;

    private void LeaveLocal()
    {
        _player.Stop();
        _session = null;
        _preparation = null;
        _anchor = null;
        _resting = false;
        _putAwayId = 0;
        _sentStatus = null;
        Score = null;
        _songPost.Reset();
        _bards.Clear();
        _state.IsActive = false;
        _monitor.Tracking = false;
        _watch.Reset();
    }

    public void Tick(IFramework framework)
    {
        var now = SyncClock.NowMs;
        if (_session != null)
            _watch.Tick(now);
        while (_inbox.TryDequeue(out var message))
            Handle(message, now);

        if (_session is not { } session)
            return;

        // A client that logged in, reloaded or connected gets the session
        if (_rosterChanged)
        {
            _rosterChanged = false;
            _sentStatus = null;
            if (IsHost)
                Send(new SyncMessage { Session = session });
        }

        UpdatePlaying(session, now);
        UpdateRest(now);
        UpdateInstrument(session, now);
        ReportOpening(session);
        ReportArrivals(session, now);
        if (IsHost)
        {
            SendAnchors(session, now);
            PostSong(session, now);
        }
        SendStatus(session);

        if (IsHost && session.State == SyncPlayState.Playing && PositionMs > (Score?.DurationMs ?? 0) + TailMs)
            Stop();
        // Without the host nobody says that the song ended: a bard finishes its part. It gets the session again if the host is back
        else if (!IsHost && _network.Find(session.HostCid) == null && (session.State != SyncPlayState.Playing || !_player.IsPlaying))
            LeaveLocal();
    }

    private void UpdatePlaying(SyncSession session, double now)
    {
        // An ensemble started (or the live input): it comes first
        if (GetBusyReason() != null)
        {
            _player.Stop();
            return;
        }

        if (session.State == SyncPlayState.Playing && _preparation is { Started: false, Problem: null, Part: { } part } preparation)
        {
            preparation.Started = true;
            var position = GetPartPosition(session, now);
            // Who joins in later must not play the lead-in over the song
            var inTime = now < session.TimeZeroMs + session.LeadInEndMs - SyncLeadIn.GetDurationMs(session.LeadIn);
            _player.Start(
                SyncLeadIn.Prepend(inTime ? session.LeadIn : SyncLeadInKind.Off, part.Notes, position, session.LeadInEndMs, part.InstrumentAt(position),
                    (instrument, key) => session.Settings.Compensate ? _timing.GetCompensation((int)instrument, key) : 0),
                session.TimeZeroMs);
        }
    }

    /// <summary>
    /// Holds the instrument the part needs at this position, so a client that joins in, or a song that was moved, gets the
    /// right one too. The song never stops for a change.
    /// </summary>
    private void UpdateInstrument(SyncSession session, double now)
    {
        if (_switching)
            return;
        if (session.PutAwayId != 0)
        {
            PutAway(session);
            return;
        }

        if (_preparation is not { Problem: null, Part: { } part } preparation || GetBusyReason() != null)
            return;

        var position = GetInstrumentPosition(session, now);
        var instrument = part.InstrumentAt(position);
        if (instrument == 0 || IsEquipped(instrument))
            return;

        // While stopped the user may put the instrument away: it is not forced on them
        if (session.State == SyncPlayState.Playing ? now < _nextSwitchMs : preparation.Equipped == instrument)
            return;
        preparation.Equipped = instrument;
        _nextSwitchMs = now + SwitchRetryMs;
        _switching = true;
        _device.ReleaseHeldKey();
        // The first instrument, taken before the song or at its start, is not one of its changes
        _ = SwitchAsync(instrument, session.State == SyncPlayState.Playing && part.CountSwitches(position) > 0 ? preparation : null);
    }

    // Once per stop: the user may take an instrument by hand afterwards
    private void PutAway(SyncSession session)
    {
        if (_putAwayId == session.PutAwayId)
            return;
        _putAwayId = session.PutAwayId;
        if (GetBusyReason() != null || PerformanceState.CurrentInstrument == 0)
            return;
        _switching = true;
        _device.ReleaseHeldKey();
        _ = SwitchAsync(0);
    }

    private async Task SwitchAsync(uint instrument, Preparation? changeOf = null)
    {
        var start = SyncClock.NowMs;
        _monitor.Note(SyncEventKind.Instrument, (int)instrument, "start");
        try
        {
            await _instruments.SwitchToAsync(instrument);
            if (changeOf != null && changeOf == _preparation)
                _lastSwitchMs = (int)(SyncClock.NowMs - start);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[BardSync] could not change the instrument");
        }
        finally
        {
            _switching = false;
            _monitor.Note(SyncEventKind.Instrument, (int)instrument, Text($"end took={SyncClock.NowMs - start:0}"));
        }
    }

    /// <summary>Where this client is in its part: the correction moves its keys from the song's position.</summary>
    private double GetPartPosition(SyncSession session, double now)
        => session.State == SyncPlayState.Playing
            ? Math.Max(session.PositionMs, now - session.TimeZeroMs - SyncTiming.GetShift(session.TimeZeroMs, GetAlignment(session, now)))
            : session.PositionMs;

    /// <summary>
    /// Where the instrument changes of this client are. A change ends the send session, and the first note after it is
    /// played without a correction: a session that needs late keys must not make its last change late too.
    /// </summary>
    private double GetInstrumentPosition(SyncSession session, double now)
    {
        if (session.State != SyncPlayState.Playing)
            return session.PositionMs;
        var alignment = GetAlignment(session, now);
        var shift = Math.Min(SyncTiming.GetShift(session.TimeZeroMs, alignment), SyncTiming.GetShift(session.TimeZeroMs, new SyncAlignment(alignment.Enabled)));
        return Math.Max(session.PositionMs, now - session.TimeZeroMs - shift);
    }

    // This client's keys opened a send session: the others have to look for its first packet
    private void ReportOpening(SyncSession session)
    {
        var id = _monitor.Grid.SessionId;
        var now = SyncClock.NowMs;
        if (_monitor.LocalEntityId == 0 || _monitor.Grid.GetSessionStartMs(now) is not { } start)
            return;
        // Asked again only while the host answers
        if (id == _openedSession && (session.State != SyncPlayState.Playing || now < _askAgainMs || GetAlignment(session, now).SessionStartMs != null))
            return;
        _openedSession = id;
        _askAgainMs = now + AskAgainMs;
        if (!session.Settings.Correct)
            return;

        var opening = new SyncOpening { Entity = _monitor.LocalEntityId, StartMs = start };
        _anchors.Expect(opening);
        Send(new SyncMessage { Opening = opening });
        _monitor.Note(SyncEventKind.Opening, -1, Text($"start={start:0.0}"));
    }

    private void ReportArrivals(SyncSession session, double now)
    {
        foreach (var measured in _watch.Collect(now, isListener: session.GetPart(OwnCid).Count == 0))
        {
            var arrival = measured with { Reporter = _monitor.LocalEntityId };
            _monitor.Note(SyncEventKind.Arrival, -1, Text($"of={arrival.Entity:X} start={arrival.StartMs:0.0} arrival={arrival.ArrivalMs:0.0} listener={arrival.FromListener}"));
            if (IsHost)
                _anchors.Observe(arrival, now);
            else
                Send(new SyncMessage { Arrival = arrival });
        }
    }

    private void SendAnchors(SyncSession session, double now)
    {
        if (session.State != SyncPlayState.Playing)
            return;

        var performers = session.Tracks.Where(t => t.Cid != 0).Select(t => t.Cid).ToHashSet();
        var online = _network.Roster.Select(m => m.Cid).ToHashSet();
        var listeners = online.Except(performers).Count();
        foreach (var anchor in _anchors.Decide(now, listeners, online.Intersect(performers).Count()))
        {
            Send(new SyncMessage { Anchor = anchor });
            _monitor.Note(SyncEventKind.Decided, -1, Text(anchor));
            ApplyAnchor(anchor);
        }
    }

    private void ApplyAnchor(SyncAnchor anchor)
    {
        if (anchor.Entity != _monitor.LocalEntityId)
            return;
        _monitor.Note(SyncEventKind.Anchor, -1, Text(anchor));
        if (!anchor.Restart)
        {
            _anchor = anchor;
            return;
        }

        var now = SyncClock.NowMs;
        // Not when that session is already over
        if (_resting || _monitor.Grid.GetSessionStartMs(now) is not { } start || Math.Abs(start - anchor.StartMs) > SyncGridTracker.PacketPeriodMs / 2.0)
            return;
        _restStartMs = now;
        _restClosedMs = 0;
        _resting = true;
    }

    private void UpdateRest(double now)
    {
        if (!_resting)
            return;
        if (_monitor.Grid.GetSessionStartMs(now) != null)
            _restClosedMs = 0;
        else if (_restClosedMs == 0)
            _restClosedMs = now;
        // The session counts as closed some time after its last packet
        if (now - _restStartMs > MaxRestMs || (_restClosedMs != 0 && now - _restClosedMs >= RestAfterCloseMs - SyncGridTracker.SessionGapMs))
            _resting = false;
    }

    // Details for the recordings
    private static string Text(FormattableString text) => FormattableString.Invariant(text);

    private static string Text(SyncAnchor anchor)
        => Text($"of={anchor.Entity:X} start={anchor.StartMs:0.0} arrival={anchor.ArrivalMs:0.0} reference={anchor.ReferenceMs:0.0}{(anchor.Restart ? " restart" : "")}");

    private void SendStatus(SyncSession session)
    {
        var status = CreateStatus(session);
        if (status == _sentStatus)
            return;
        _sentStatus = status;
        _bards[status.Cid] = status;
        Send(new SyncMessage { Status = status });
    }

    private SyncBardStatus CreateStatus(SyncSession session)
    {
        var status = new SyncBardStatus { Cid = OwnCid, Skipped = _player.Skipped, LastSwitchMs = _lastSwitchMs };
        if (_preparation is not { } preparation)
            return status;
        if (preparation.Problem is { } problem)
            return status with { State = SyncBardState.Problem, Problem = problem, MissingSong = preparation.MissingSong };
        if (preparation.Part is not { } part)
            return status with { State = SyncBardState.Loading };
        status = status with { Unplayable = part.Unplayable, Switches = part.Switches.Count };
        var now = SyncClock.NowMs;
        var position = GetInstrumentPosition(session, now);
        status = status with { SwitchesDone = part.CountSwitches(position) };
        var instrument = part.InstrumentAt(position);
        if (instrument == 0)
            return status with { State = SyncBardState.Ready };
        if (GetBusyReason() is { } busy)
            return status with { State = SyncBardState.Problem, Problem = $"Busy: {busy}" };
        // Not a problem: it takes the instrument when the song plays
        if (session.PutAwayId != 0)
            return status with { State = SyncBardState.Ready };
        if (_switching)
            return status with { State = SyncBardState.Switching };
        if (!IsEquipped(instrument))
            return status with { State = SyncBardState.Problem, Problem = $"{InstrumentHelper.GetTrackName(instrument)} not equipped" };

        var alignment = GetAlignment(session, now);
        return status with
        {
            State = _player.IsPlaying ? SyncBardState.Playing : SyncBardState.Ready,
            CorrectionMs = alignment.SessionStartMs != null && _anchor is { } anchor
                ? (int)Math.Round(anchor.ReferenceMs - (anchor.ArrivalMs - anchor.StartMs))
                : null,
        };
    }

    private static bool IsEquipped(uint instrument)
        => AgentPerformanceMode.IsInPerformanceMode && InstrumentSwitchPlanner.CanShareInstrument(PerformanceState.CurrentInstrument, instrument);

    // ==================== Notes (ticker thread) ====================

    private void OnDeviceTick()
    {
        var now = SyncClock.NowMs;
        _player.Tick(now, _session is { } session ? GetAlignment(session, now) : default);
    }

    private SyncAlignment GetAlignment(SyncSession session, double now)
    {
        if (!session.Settings.Correct)
            return new SyncAlignment(false);

        // The anchor is good only for the send session it was measured on
        if (_anchor is not { } anchor || _monitor.Grid.GetSessionStartMs(now) is not { } start || Math.Abs(start - anchor.StartMs) > SyncGridTracker.PacketPeriodMs / 2.0)
            return new SyncAlignment(true);

        return new SyncAlignment(true, start, SyncTiming.GetSlotShift(session.TimeZeroMs, anchor.ReferenceMs, anchor.ArrivalMs));
    }

    bool ISyncOutput.Press(in SyncNote note)
        => !_switching && !_resting && IsEquipped(note.Instrument) && _device.PressKey(note.Key, InstrumentHelper.GetGuitarTone(note.Instrument));

    void ISyncOutput.Release(int key) => _device.ReleaseKey(key);

    private void OnRosterChanged() => _rosterChanged = true;

    private void OnLinkChanging()
    {
        if (IsHost)
            Leave();
        else if (_session != null)
            LeaveLocal();
        _left = default;
        _inbox.Clear();
    }

    public void Dispose()
    {
        _device.Ticked -= OnDeviceTick;
        _monitor.PacketReceived -= _watch.Observe;
        _network.RosterChanged -= OnRosterChanged;
        _network.Received -= _inbox.Enqueue;
        _network.LinkChanging -= OnLinkChanging;
        if (_session != null)
            _device.ReleaseHeldKey();
        _state.IsActive = false;
    }
}
