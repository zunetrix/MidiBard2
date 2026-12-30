using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Dalamud;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility;

using FFXIVClientStructs.FFXIV.Client.Sound;

using InteropGenerator.Runtime;

using MidiBard.Control;
using MidiBard.Managers;

namespace MidiBard.SoloSync.Diagnostics;

/// <summary>
/// Observes each step of a solo note: key pressed, packet sent, packet received from others, sound started. It only
/// reads. The hooks are created the first time they are needed and run only while observing, tracking or recording.
/// </summary>
internal sealed unsafe class SoloSyncMonitor : IFrameworkTickable, IDisposable
{
    public const int MaxLiveEvents = 300;

    // About an hour with a few performers; a forgotten recording must not eat the memory.
    private const int MaxRecordedEvents = 200_000;

    // Sent packet: note count at +0x9, 10 notes at +0x10, 10 tones right after.
    private const int SendNotesOffset = 0x10;

    // Received payload (SoloPerformanceIpc): note count, 10 notes, 10 tones.
    private const int ReceiveNotesOffset = 1;

    private const double ActorIntervalMs = 1000;
    private const string InstrumentPath = "sound/instruments/";

    private delegate void SoloSendDelegate(nint packet);
    private delegate nint SoloReceiveDelegate(uint sourceId, nint data);
    private delegate SoundData* PlaySoundDelegate(
        SoundManager* soundManager, CStringPointer path, float volume, uint fadeInDuration, float posX, float posY, float posZ,
        float speed, int a9, uint soundNumber, bool autoRelease, SoundVolumeCategory volumeCategory, bool a13, int midiNote,
        bool a15, bool defaultFadeOut, bool isPositional, bool a18);

    private readonly BardPlayDevice _device;
    private readonly object _gate = new();
    private readonly Queue<SoloEvent> _live = new();
    private readonly HashSet<uint> _sources = [];
    private List<SoloEvent>? _recording;

    private Hook<SoloSendDelegate>? _sendHook;
    private Hook<SoloReceiveDelegate>? _receiveHook;
    private Hook<PlaySoundDelegate>? _soundHook;

    private bool _observing;
    private bool _tracking;
    private volatile bool _active;
    private double _nextActorsMs;
    private uint _localEntityId;
    private string _localName = "";

    public SoloSyncMonitor(BardPlayDevice device)
    {
        _device = device;
        _device.KeyChanged += OnKey;
    }

    /// <summary>Slot grid of this client's current send session.</summary>
    public SoloGridTracker Grid { get; } = new();

    /// <summary>A solo packet arrived: performer and time. Raised on the game's thread, while observing, tracking or recording.</summary>
    public event Action<uint, double>? PacketReceived;

    /// <summary>This client's entity; 0 until the first tick of an observation.</summary>
    public uint LocalEntityId => _localEntityId;

    /// <summary>Why something is not observed, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Keeps the last events for the debug window; turning it off leaves the ones already there.</summary>
    public bool Observing
    {
        get => _observing;
        set
        {
            _observing = value;
            UpdateHooks();
        }
    }

    /// <summary>Follows the packets for a Solo Sync session, without the sounds.</summary>
    public bool Tracking
    {
        get => _tracking;
        set
        {
            _tracking = value;
            UpdateHooks();
        }
    }

    public bool IsRecording => _recording != null;

    public int RecordedCount
    {
        get
        {
            lock (_gate)
                return _recording?.Count ?? 0;
        }
    }

    public void StartRecording()
    {
        lock (_gate)
        {
            _recording = [];
            _sources.Clear();
        }

        _nextActorsMs = 0;
        UpdateHooks();
    }

    /// <summary>Ends the recording and returns it; null when none was running.</summary>
    public SoloRecording? StopRecording()
    {
        List<SoloEvent>? events;
        lock (_gate)
        {
            events = _recording;
            _recording = null;
        }

        UpdateHooks();
        return events == null ? null : new SoloRecording(SoloRecordingFile.MachineId, _localEntityId, _localName, events);
    }

    /// <summary>Saves a recording to <paramref name="folder"/>, one file per client.</summary>
    public static void Save(SoloRecording recording, string folder)
    {
        Directory.CreateDirectory(folder);
        using var writer = new StreamWriter(Path.Combine(folder, $"{recording.Machine}-{recording.EntityId:X}{SoloRecordingFile.Extension}"));
        SoloRecordingFile.Write(writer, recording);
    }

    /// <summary>Adds what a test did on this client to the events.</summary>
    public void Note(SoloEventKind kind, int key, string text = "")
    {
        if (_active)
            Add(new SoloEvent(SyncClock.NowMs, kind) { Source = _localEntityId, Key = key, Text = text });
    }

    /// <summary>The last events, oldest first.</summary>
    public List<SoloEvent> GetLiveEvents()
    {
        lock (_gate)
            return _live.ToList();
    }

    public void ClearLiveEvents()
    {
        lock (_gate)
            _live.Clear();
    }

    /// <summary>Notes who this client is, and where the performers stand (sounds only tell a position).</summary>
    public void Tick(IFramework framework)
    {
        if (!_active || SyncClock.NowMs < _nextActorsMs)
            return;
        _nextActorsMs = SyncClock.NowMs + ActorIntervalMs;

        if (DalamudApi.ObjectTable.LocalPlayer is not { } player)
            return;
        _localEntityId = player.EntityId;
        _localName = player.Name.TextValue;

        HashSet<uint> sources;
        lock (_gate)
        {
            if (_recording == null)
                return;
            sources = [.. _sources, player.EntityId];
        }

        foreach (var actor in DalamudApi.ObjectTable.PlayerObjects.Where(o => sources.Contains(o.EntityId)))
        {
            Add(new SoloEvent(SyncClock.NowMs, SoloEventKind.Actor)
            {
                Source = actor.EntityId,
                Text = actor.Name.TextValue,
                X = actor.Position.X,
                Y = actor.Position.Y,
                Z = actor.Position.Z,
            }, live: false);
        }
    }

    private void UpdateHooks()
    {
        var active = _observing || _tracking || IsRecording;
        if (active && !_active)
        {
            _nextActorsMs = 0;
            Grid.Reset();
        }

        if (active)
            CreateHooks();
        _active = active;
        Toggle(_sendHook, active);
        Toggle(_receiveHook, active);
        Toggle(_soundHook, _observing || IsRecording);
    }

    private void CreateHooks()
    {
        var problems = new List<string>();
        _sendHook ??= Create<SoloSendDelegate>("sent packets", Offsets.SoloSendHandler, OnSend, problems);
        _receiveHook ??= Create<SoloReceiveDelegate>("received packets", Offsets.SoloReceivedHandler, OnReceive, problems);
        _soundHook ??= Create<PlaySoundDelegate>("sounds", (nint)SoundManager.MemberFunctionPointers.PlaySound, OnSound, problems);
        Problem = problems.Count == 0 ? null : $"Not observed on this game version: {string.Join(", ", problems)}";
    }

    private static Hook<T>? Create<T>(string what, nint address, T detour, List<string> problems) where T : Delegate
    {
        try
        {
            if (address != 0)
                return DalamudApi.GameInteropProvider.HookFromAddress(address, detour);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Warning(e, $"[SoloSync] could not hook {what}");
        }

        problems.Add(what);
        return null;
    }

    private static void Toggle<T>(Hook<T>? hook, bool enable) where T : Delegate
    {
        if (hook == null || hook.IsEnabled == enable)
            return;
        if (enable)
            hook.Enable();
        else
            hook.Disable();
    }

    private void OnKey(int key, bool down)
    {
        if (_active)
            Add(new SoloEvent(SyncClock.NowMs, down ? SoloEventKind.KeyDown : SoloEventKind.KeyUp) { Source = _localEntityId, Key = key });
    }

    private void OnSend(nint packet)
    {
        try
        {
            var now = SyncClock.NowMs;
            var notes = AddPacket(now, SoloEventKind.Sent, _localEntityId, packet + SendNotesOffset);
            Grid.ObserveSend((long)now, isEmpty: notes?.All(n => n == SoloPacket.Empty) == true);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SoloSync] error reading a sent packet");
        }

        _sendHook!.Original(packet);
    }

    private nint OnReceive(uint sourceId, nint data)
    {
        try
        {
            var now = SyncClock.NowMs;
            AddPacket(now, SoloEventKind.Received, sourceId, data + ReceiveNotesOffset);
            PacketReceived?.Invoke(sourceId, now);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SoloSync] error reading a received packet");
        }

        return _receiveHook!.Original(sourceId, data);
    }

    private byte[]? AddPacket(double now, SoloEventKind kind, uint source, nint notes)
    {
        // SafeMemory: a wrong address after a game update gives no data instead of a crash
        if (!SafeMemory.ReadBytes(notes, SoloPacket.SlotCount * 2, out var bytes) || bytes == null)
            return null;

        var slots = bytes[..SoloPacket.SlotCount];
        Add(new SoloEvent(now, kind)
        {
            Source = source,
            Notes = slots,
            Tones = bytes[SoloPacket.SlotCount..],
        });
        return slots;
    }

    private SoundData* OnSound(
        SoundManager* soundManager, CStringPointer path, float volume, uint fadeInDuration, float posX, float posY, float posZ,
        float speed, int a9, uint soundNumber, bool autoRelease, SoundVolumeCategory volumeCategory, bool a13, int midiNote,
        bool a15, bool defaultFadeOut, bool isPositional, bool a18)
    {
        try
        {
            var now = SyncClock.NowMs;
            var text = path.ExtractText();
            if (text.StartsWith(InstrumentPath, StringComparison.OrdinalIgnoreCase))
                Add(new SoloEvent(now, SoloEventKind.Sound) { Key = midiNote, Text = text, X = posX, Y = posY, Z = posZ });
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SoloSync] error reading a sound");
        }

        return _soundHook!.Original(soundManager, path, volume, fadeInDuration, posX, posY, posZ, speed, a9, soundNumber, autoRelease,
            volumeCategory, a13, midiNote, a15, defaultFadeOut, isPositional, a18);
    }

    // Called from the game, network and MIDI threads
    private void Add(SoloEvent e, bool live = true)
    {
        lock (_gate)
        {
            if (e.Kind == SoloEventKind.Received)
                _sources.Add(e.Source);

            if (_recording is { Count: < MaxRecordedEvents })
                _recording.Add(e);

            // a session or a recording also runs the hooks: the list is only for the debug window
            if (!live || !_observing)
                return;
            _live.Enqueue(e);
            if (_live.Count > MaxLiveEvents)
                _live.Dequeue();
        }
    }

    public void Dispose()
    {
        _device.KeyChanged -= OnKey;
        _active = false;
        _sendHook?.Dispose();
        _receiveHook?.Dispose();
        _soundHook?.Dispose();
    }
}
