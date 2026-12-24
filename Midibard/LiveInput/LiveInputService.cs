using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;

using MidiBard.Control;
using MidiBard.Control.CharacterControl;
using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.Structs;
using MidiBard.Util;

using ZuneCommon.Peers;

namespace MidiBard.LiveInput;

/// <summary>
/// Live input across the local clients (docs/live-input-plan.md). The Host (the client that started the session)
/// stamps each event of its source with the machine clock and sends it to the others; every client, the Host
/// included, plays the notes of its own slots through the same key path as playback. In solo mode on arrival; in
/// ensemble mode <see cref="LiveSessionInfo.BufferMs"/> after the Host received them, once the ensemble started, with
/// the instrument compensation.
/// </summary>
internal sealed class LiveInputService : IDisposable
{
    private readonly Configuration _config;
    private readonly IpcProvider _ipc;
    private readonly BardPlayDevice _device;
    private readonly EnsembleTiming _timing;
    private readonly EnsembleController _ensemble;
    private readonly InstrumentSwitcher _instrumentSwitcher;
    private readonly LiveSessionState _state;

    private readonly PeerNetwork _peers;

    // Host: chords of the slots with a chord mode. The gate also keeps its notes in order between the source's thread
    // and the ticker's.
    private readonly object _chordGate = new();
    private readonly List<LiveChordOutput> _chordOutput = new();
    private volatile LiveChordEngine? _chords;

    private uint _sequence;
    private ulong _ownCid;
    private volatile bool _suppressRestart;

    public LiveInputService(
        Configuration config,
        IpcProvider ipc,
        BardPlayDevice device,
        EnsembleTiming timing,
        EnsembleController ensemble,
        InstrumentSwitcher instrumentSwitcher,
        LiveSessionState state,
        PeerNetwork peers)
    {
        _config = config;
        _ipc = ipc;
        _device = device;
        _timing = timing;
        _ensemble = ensemble;
        _instrumentSwitcher = instrumentSwitcher;
        _state = state;
        _peers = peers;
        _device.Ticked += AdvanceChords;
        FileSource = new MidiFileLiveSource(config, Submit);
    }

    public LiveSessionState State => _state;

    public LiveInputStats Stats { get; } = new();

    /// <summary>Notes held on the source (Host side), for the visual keyboard.</summary>
    public LiveKeyboardMonitor Keyboard { get; } = new();

    /// <summary>Debug source: a MIDI file played as if a DAW sent it.</summary>
    public MidiFileLiveSource FileSource { get; }

    private ulong OwnCid
    {
        get
        {
            var cid = DalamudApi.PlayerState.ContentId;
            if (cid != 0) _ownCid = cid;
            return _ownCid;
        }
    }

    /// <summary>The preset selected in the configuration (the first one when the name matches none), or null when there is none.</summary>
    public LiveRoutingPreset? SelectedPreset()
    {
        var presets = _config.LiveRoutingPresets;
        return presets.FirstOrDefault(p => p.Name == _config.LiveSelectedPreset) ?? presets.FirstOrDefault();
    }

    // ==================== Presets ====================

    /// <summary>Saves the presets and sends them to the other local clients, so a later save there writes the same presets.</summary>
    public void SavePresets()
    {
        _config.SaveInBackground();
        _ipc.LivePresets(new LivePresetsInfo
        {
            Presets = _config.LiveRoutingPresets.ConvertAll(p => p.Clone()),
            Selected = _config.LiveSelectedPreset,
            HasComputerKeys = true,
            ComputerKeys = _config.LiveComputerKeys?.ConvertAll(k => new LiveComputerKey { Vk = k.Vk, Semitone = k.Semitone }),
            OctaveDownKey = _config.LiveOctaveDownKey,
            OctaveUpKey = _config.LiveOctaveUpKey,
        });
    }

    /// <summary>Presets (and computer keyboard keys) edited on another client: replaces this client's copy (the sender saved them).</summary>
    public void ApplyRemotePresets(LivePresetsInfo presets)
    {
        _ = DalamudApi.Framework.RunOnFrameworkThread(() =>
        {
            _config.LiveRoutingPresets = presets.Presets ?? new();
            _config.LiveSelectedPreset = presets.Selected ?? string.Empty;
            if (presets.HasComputerKeys)
            {
                _config.LiveComputerKeys = presets.ComputerKeys;
                _config.LiveOctaveDownKey = presets.OctaveDownKey;
                _config.LiveOctaveUpKey = presets.OctaveUpKey;
            }
        });
    }

    // ==================== Session (Host) ====================

    /// <summary>
    /// Starts a live session with this client as Host: every client equips its instrument. In ensemble mode the
    /// ensemble itself starts with <see cref="BeginEnsemble"/>, once the instruments are out.
    /// </summary>
    public void Start(LiveRoutingPreset preset, LiveMode mode)
    {
        var session = new LiveSessionInfo
        {
            Active = true,
            HostCid = OwnCid,
            HostName = DalamudApi.PlayerState.CharacterName ?? string.Empty,
            Mode = mode,
            Preset = preset.Clone(),
            BufferMs = Math.Clamp(_config.LiveBufferMs, 0, BardPlayDevice.MaxLiveDelayMs),
            Equip = true,
        };

        Stats.Reset();
        _ipc.LiveSession(session);
        ApplySession(session, isHost: true);
    }

    /// <summary>Sends the edited preset to the running session (instruments equipped again, no ready check).</summary>
    public void UpdatePreset(LiveRoutingPreset preset) => Resend(preset, s => s.Equip = true);

    /// <summary>The chord times and limits, on the running session at once: only the Host reads them.</summary>
    public void UpdateChordSettings(LiveChordSettings settings)
    {
        if (!_state.IsHost || _state.Session is not { } session) return;
        lock (_chordGate)
            session.Preset.Chords = settings.Clone();
    }

    /// <summary>Ensemble: every client equips its instrument again, then the party leader's client begins the ready check.</summary>
    public void BeginEnsemble() => Resend(null, s =>
    {
        s.Equip = true;
        s.BeginReadyCheck = true;
    });

    /// <summary>Ensemble: the party leader's client stops the running ensemble (no automatic restart).</summary>
    public void StopEnsemble() => Resend(null, s => s.StopEnsemble = true);

    // The running session again (the given preset, or the current one), with the actions set by `actions`.
    private void Resend(LiveRoutingPreset? preset, Action<LiveSessionInfo> actions)
    {
        if (!_state.IsHost || _state.Session is not { } current) return;

        // while the slots the notes were sent to are still the ones every client has
        ReleaseChords();

        var session = new LiveSessionInfo
        {
            Active = true,
            HostCid = current.HostCid,
            HostName = current.HostName,
            Mode = current.Mode,
            Preset = preset?.Clone() ?? current.Preset,
            BufferMs = Math.Clamp(_config.LiveBufferMs, 0, BardPlayDevice.MaxLiveDelayMs),
        };
        actions(session);

        _ipc.LiveSession(session);
        ApplySession(session, isHost: true);
    }

    /// <summary>Stops the session on every client (any client may stop it).</summary>
    public void Stop()
    {
        FileSource.Stop();
        var session = new LiveSessionInfo { Active = false, HostCid = _state.Session?.HostCid ?? 0 };
        _ipc.LiveSession(session);
        ApplySession(session, isHost: false);
    }

    /// <summary>Every client equips the instrument of its slot in <paramref name="preset"/>; works with or without a session.</summary>
    public void EquipAll(LiveRoutingPreset preset)
    {
        var copy = preset.Clone();
        _ipc.LiveEquip(copy);
        EquipLocal(copy);
    }

    /// <summary>Every client puts its instrument away, in a party or not, like <see cref="EquipAll"/>.</summary>
    public void UnequipAll()
    {
        Panic();
        _ipc.LiveUnequip();
        _instrumentSwitcher.SwitchToContinue(0);
    }

    /// <summary>This client equips the instrument of its slot in <paramref name="preset"/>.</summary>
    public void EquipLocal(LiveRoutingPreset preset) => _ = EquipAsync(preset);

    private async Task EquipAsync(LiveRoutingPreset preset)
    {
        try
        {
            var cid = OwnCid;
            if (LiveRouter.InstrumentFor(preset, cid) is { } instrument)
            {
                DalamudApi.PluginLog.Information($"[Live] equipping {InstrumentHelper.GetDisplayName(instrument)}");
                await _instrumentSwitcher.SwitchToAsync(instrument);
            }
            else
            {
                var slots = string.Join(", ", preset.Slots.Select(s => $"{s.CharacterName}={s.Cid}{(s.Enabled ? "" : " off")}/{s.Instrument}"));
                DalamudApi.PluginLog.Information($"[Live] nothing to equip: no enabled slot with an instrument for {DalamudApi.PlayerState.CharacterName} ({cid}); slots: {slots}");
            }
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[Live] error equipping");
        }
    }

    /// <summary>Every client releases its key and drops the live notes still waiting.</summary>
    public void Panic()
    {
        Keyboard.Clear();
        _ipc.LivePanic();
        PanicLocal();
    }

    // ==================== Session (receivers) ====================

    /// <summary>A session from another client: that client is the Host now.</summary>
    public void ApplyRemoteSession(LiveSessionInfo session)
    {
        // another Host, or the session stopped: this client's debug file must not go on playing on its own
        if (!session.Active || session.HostCid != OwnCid)
            FileSource.Stop();

        ApplySession(session, isHost: false);
    }

    private void ApplySession(LiveSessionInfo session, bool isHost)
    {
        var previous = _state.Session;
        _state.Set(session.Active ? session : null, isHost && session.Active);
        lock (_chordGate)
        {
            _chords = isHost && session.Active && session.Preset.Slots.Any(s => s.Chords != LiveChordMode.Off)
                ? new LiveChordEngine(session.Preset, note => TrackInfo.TranslateNoteNumber(note, _config.TransposeGlobal, _config.AdaptNotesOOR), IsOnline)
                : null;
        }

        if (previous != null && (!session.Active || previous.Mode != session.Mode))
            PanicLocal();

        if (!session.Active)
        {
            DalamudApi.PluginLog.Information("[Live] session stopped");
            return;
        }

        DalamudApi.PluginLog.Information($"[Live] session {(isHost ? "hosted" : $"from {session.HostName}")} on {DalamudApi.PlayerState.CharacterName}: {session.Mode}, preset \"{session.Preset.Name}\", buffer {session.BufferMs} ms");

        if (session.StopEnsemble)
            StopEnsembleLocal();

        if (session.Equip || session.BeginReadyCheck)
            _ = PrepareAsync(session);
    }

    // Equips this client's instrument, then (ensemble, party leader) begins the ready check.
    private async Task PrepareAsync(LiveSessionInfo session)
    {
        try
        {
            if (session.Equip)
                await EquipAsync(session.Preset);

            if (session.BeginReadyCheck && session.Mode == LiveMode.Ensemble)
                await DalamudApi.Framework.RunOnFrameworkThread(BeginReadyCheckIfLeader);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[Live] error preparing the session");
        }
    }

    private void BeginReadyCheckIfLeader()
    {
        var party = Plugin.Party.Current;
        if (!party.IsInParty)
        {
            DalamudApi.PluginLog.Warning("[Live] ready check: not in a party (an ensemble needs a party)");
            return;
        }
        if (!party.IsPartyLeader)
        {
            DalamudApi.PluginLog.Information($"[Live] ready check: left to the party leader ({party.Leader?.Name ?? "unknown"})");
            return;
        }
        if (AgentPerformanceMetronome.IsEnsembleModeRunning)
        {
            DalamudApi.PluginLog.Information("[Live] ready check: the ensemble is already running");
            return;
        }

        if (!AgentPerformanceMode.IsInPerformanceMode)
            DalamudApi.PluginLog.Warning("[Live] ready check: the party leader holds no instrument; the game may refuse the ready check");

        _suppressRestart = false;
        DalamudApi.PluginLog.Information($"[Live] beginning the ready check in {_config.PreReadyCheckDelayMs} ms");
        _ensemble.BeginReadyCheck(Math.Max(1, _config.PreReadyCheckDelayMs));
    }

    private void StopEnsembleLocal()
    {
        // every client: the end that follows is a stop, not a reason to restart
        _suppressRestart = true;
        if (!Plugin.Party.Current.IsPartyLeader) return;

        _ = DalamudApi.Framework.RunOnFrameworkThread(() =>
        {
            if (!AgentPerformanceMetronome.IsEnsembleModeRunning) return;
            DalamudApi.PluginLog.Information("[Live] stopping the ensemble");
            _ensemble.Stop();
        });
    }

    /// <summary>Called on the framework thread when the game ended a live ensemble: releases the keys and, when configured, the leader begins a new ready check (every client then counts down and starts again).</summary>
    public void OnEnsembleEnded()
    {
        _timing.Reset();
        PanicLocal();

        var stopped = _suppressRestart;
        _suppressRestart = false;
        if (stopped)
        {
            DalamudApi.PluginLog.Information("[Live] ensemble stopped");
            return;
        }

        if (_config.LiveAutoRestart && _state.IsEnsemble && Plugin.Party.Current.IsPartyLeader)
        {
            DalamudApi.PluginLog.Information("[Live] ensemble ended, restarting (ready check)");
            _ensemble.BeginReadyCheck(Math.Max(1, _config.LiveRestartDelayMs));
        }
    }

    public void PanicLocal()
    {
        lock (_chordGate)
        {
            // every client releases its key by itself: nothing to send
            _chords?.Reset(_chordOutput);
            _chordOutput.Clear();
        }
        _device.ClearLiveEvents();
        _device.ReleaseHeldKey();
    }

    // ==================== Events ====================

    /// <summary>
    /// An event from this client's source (device, MIDI file, virtual keyboard). Forwarded and played when this client
    /// hosts the session; consumed without effect when another client hosts it. False when no session runs (the caller
    /// keeps the old behavior: play everything here).
    /// </summary>
    public bool TrySubmit(MidiEvent midiEvent)
    {
        Keyboard.Observe(midiEvent);

        if (!_state.IsActive) return false;
        if (!_state.IsHost) return true;
        if (!LiveRouter.IsRoutable(midiEvent)) return true;

        if (midiEvent is NoteEvent note && SubmitToChords(note)) return true;

        Keyboard.MarkSlots(_state.Session?.Preset, midiEvent);
        Send(midiEvent, LiveRouter.NowMs, LiveRouter.AnySlot);
        return true;
    }

    // Host: to the other clients, and played here
    private void Send(MidiEvent midiEvent, double timestampMs, byte slot)
    {
        var sequence = Interlocked.Increment(ref _sequence);
        if (!LiveRouter.TryEncode(midiEvent, timestampMs, sequence, out var packet)) return;
        packet.Slot = slot;
        _ipc.LiveMidiEvent(packet);
        Play(packet, midiEvent, isLocal: true);
    }

    // ==================== Chords (Host) ====================

    // Gives the note to the slots with a chord mode; true when no other slot plays it.
    private bool SubmitToChords(NoteEvent note)
    {
        if (_chords == null) return false;
        lock (_chordGate)
        {
            if (_chords is not { } chords || !chords.Accepts(note.NoteNumber, note.Channel)) return false;

            var now = LiveRouter.NowMs;
            if (note is NoteOnEvent && note.Velocity > 0)
                chords.Press(note.NoteNumber, note.Channel, note.Velocity, now, _chordOutput);
            else
                chords.Release(note.NoteNumber, note.Channel, now, _chordOutput);
            SendChordOutput(now);
        }

        return _state.Session?.Preset.Slots.Any(s => LiveRouter.AcceptsDirect(s, note)) != true;
    }

    // Every millisecond, on the device's ticker thread
    private void AdvanceChords()
    {
        if (_chords == null) return;
        lock (_chordGate)
        {
            if (_chords is not { } chords) return;
            var now = LiveRouter.NowMs;
            chords.Advance(now, _chordOutput);
            SendChordOutput(now);
        }
    }

    private void ReleaseChords()
    {
        lock (_chordGate)
        {
            _chords?.Reset(_chordOutput);
            SendChordOutput(LiveRouter.NowMs);
        }
    }

    // The notes of one chord share the timestamp: BardPlayDevice keeps their order
    private void SendChordOutput(double now)
    {
        if (_chordOutput.Count == 0) return;
        foreach (var output in _chordOutput)
        {
            var note = (SevenBitNumber)(byte)output.Note;
            var velocity = (SevenBitNumber)(byte)output.Velocity;
            var channel = (FourBitNumber)(byte)output.Channel;
            if (output.IsOn)
                Keyboard.MarkSlot(output.Slot);
            Send(output.IsOn ? new NoteOnEvent(note, velocity) { Channel = channel } : new NoteOffEvent(note, velocity) { Channel = channel }, now, (byte)output.Slot);
        }
        _chordOutput.Clear();
    }

    private bool IsOnline(ulong cid) => cid != 0 && (cid == _ownCid || _peers.Peers.Any(p => p.IsOnline && p.ContentId == cid));

    /// <summary>How the last key presses were read (chord or single note), oldest first; empty without a chord mode or on another client.</summary>
    public IReadOnlyList<LiveChordDecision> ChordDecisions()
    {
        lock (_chordGate)
            return _chords?.Decisions ?? [];
    }

    /// <summary>A debug source's event: routed when a session runs, otherwise played here as a device event would be.</summary>
    public void Submit(MidiEvent midiEvent)
    {
        if (!TrySubmit(midiEvent))
            _device.SendEventWithMetadata(midiEvent, new BardPlayDevice.MidiDeviceMetaData());
    }

    /// <summary>An event the Host sent.</summary>
    public void HandleRemotePacket(LiveMidiPacket packet)
    {
        if (!_state.IsActive || _state.IsHost) return;
        if (LiveRouter.Decode(packet) is not { } midiEvent) return;
        Play(packet, midiEvent, isLocal: false);
    }

    private void Play(in LiveMidiPacket packet, MidiEvent midiEvent, bool isLocal)
    {
        if (_state.Session is not { } session) return;

        var now = LiveRouter.NowMs;
        if (!isLocal)
            Stats.AddLatency(now - packet.TimestampMs);
        Stats.CountReceived();

        var slots = LiveRouter.RoutePacket(session.Preset, OwnCid, midiEvent, packet.Slot);
        if (slots.Count == 0)
        {
            Stats.CountFiltered();
            return;
        }

        var ensemble = session.Mode == LiveMode.Ensemble;
        // Ensemble: the keys are only taken once the ensemble started (same moment playback starts).
        if (ensemble && !_timing.IsRunning)
        {
            Stats.CountGated();
            return;
        }

        // Solo: each client sends its notes to the server in ~50 ms slots on its own grid, so holding the notes to line
        // the local clients up does not change what the listeners hear; it only adds latency. Play them on arrival.
        var delay = 0;
        if (ensemble)
        {
            delay = LiveRouter.ComputeDelayMs(packet.TimestampMs, now, session.BufferMs, BardPlayDevice.MaxLiveDelayMs, out var late);
            if (late) Stats.CountLate();
        }

        foreach (var slot in slots)
            _device.QueueLiveEvent(midiEvent, slot.Transpose, delay, compensate: ensemble, packet.TimestampMs);

        Stats.CountPlayed();
    }

    public void Dispose()
    {
        _device.Ticked -= AdvanceChords;
        FileSource.Dispose();
        if (_state.IsActive)
            PanicLocal();
        _state.Set(null, false);
    }
}
