using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Multimedia;

using MidiBard.BardSync;
using MidiBard.Control.MidiControl;
using MidiBard.Control.SoloInstruments;
using MidiBard.Managers;
using MidiBard.Structs;

namespace MidiBard.Control;

internal sealed class BardPlayDevice : IOutputDevice
{
    private readonly Configuration _config;
    // Immutable snapshot stored as a volatile reference - CLR guarantees atomic
    // reads/writes for reference-type fields, so no lock is needed here.
    private sealed record LastNoteOnState(MidiPlaybackMetaData Metadata, int DelayMs);
    private volatile LastNoteOnState _lastNoteOn;
    private sealed record LastLiveNoteOn(double TimestampMs, double PlayAtMs);
    private volatile LastLiveNoteOn? _lastLiveNoteOn;
    public abstract record MidiEventMetaData;
    public record MidiDeviceMetaData : MidiEventMetaData;
    // public record MidiPlaybackMetaData(int TrackIndex, long Time, int EventValue) : MidiEventMetaData
    // {
    //     public int EventValueTransposed => EventValue >= 0 ? GetNoteNumberTranslatedByTrack(EventValue, TrackIndex) : EventValue;
    // }
    public record MidiPlaybackMetaData(
        BardPlayDevice Device,
        int TrackIndex,
        long Time,
        int EventValue
    ) : MidiEventMetaData
    {
        public int EventValueTransposed =>
            EventValue >= 0
                ? Device.GetNoteNumberTranslatedByTrack(EventValue, TrackIndex)
                : EventValue;
    }

    /// <summary>A live input event (see <c>LiveInputService</c>): played with the slot's transpose, no track.</summary>
    public record LiveInputMetaData(int Transpose) : MidiEventMetaData;

    private readonly MidiClock PlaybackTicker;
    private readonly ConcurrentQueue<(MidiEvent, MidiPlaybackMetaData)>[] MidiEventsBuffer;
    // Live input events, on the same 1 ms slots as MidiEventsBuffer; played in arrival order.
    private readonly ConcurrentQueue<(MidiEvent, int Transpose)>[] LiveEventsBuffer;
    const int BufferLength = 500;

    /// <summary>The longest delay a live event can be scheduled with (the buffer's length, less the slot being played).</summary>
    public const int MaxLiveDelayMs = BufferLength - 2;

    private readonly PlaybackSession _session;
    private readonly EnsembleTiming _timing;
    private readonly SoloInstrumentPlans _soloInstruments;

    public BardPlayDevice(Configuration config, PlaybackSession session, EnsembleTiming timing, SoloInstrumentPlans soloInstruments)
    {
        _config = config;
        _session = session;
        _timing = timing;
        _soloInstruments = soloInstruments;

        _lastNoteOn = new LastNoteOnState(new MidiPlaybackMetaData(this, -1, -1, -1), 0);

        Channels = new ChannelState[16];
        CurrentChannel = FourBitNumber.MinValue;
        MidiEventsBuffer = new ConcurrentQueue<(MidiEvent, MidiPlaybackMetaData)>[BufferLength];
        for (var i = 0; i < MidiEventsBuffer.Length; i++)
        {
            MidiEventsBuffer[i] = new ConcurrentQueue<(MidiEvent, MidiPlaybackMetaData)>();
        }

        LiveEventsBuffer = new ConcurrentQueue<(MidiEvent, int)>[BufferLength];
        for (var i = 0; i < LiveEventsBuffer.Length; i++)
        {
            LiveEventsBuffer[i] = new ConcurrentQueue<(MidiEvent, int)>();
        }

        PlaybackTicker = new MidiClock(false, new HighPrecisionTickGenerator(), TimeSpan.FromMilliseconds(1));
        PlaybackTicker.Ticked += PlaybackTickerTicked;
        PlaybackTicker.Restart();
    }

    private long _currentBufferIndex;
    private long CurrentBufferIndex => Interlocked.Read(ref _currentBufferIndex);

    /// <summary>Raised about every millisecond on the ticker thread, before the events due are played.</summary>
    public event Action? Ticked;

    /// <summary>Raised after a performance key (0-36) was pressed (true) or released (false), on the thread that did it.</summary>
    public event Action<int, bool>? KeyChanged;

    private void PlaybackTickerTicked(object sender, EventArgs e)
    {
        if (IsDisposed) return;
        try
        {
            Ticked?.Invoke();
        }
        catch (Exception exception)
        {
            DalamudApi.PluginLog.Error(exception, "error in a tick handler");
        }

        try
        {
            var idx = Interlocked.Read(ref _currentBufferIndex);
            var slot = MidiEventsBuffer[idx];

            // Ticker is the sole consumer of slot idx; enqueuers only write to
            // idx+1 or later, so no lock is needed here.
            if (!slot.IsEmpty)
            {
                // Drain the slot - TryDequeue also serves as the Clear.
                var items = new List<(MidiEvent, MidiPlaybackMetaData)>(slot.Count);
                while (slot.TryDequeue(out var item))
                    items.Add(item);

                foreach (var (midiEvent, (device, trackIndex, time, eventValue)) in items.OrderBy(i => i.Item2.EventValueTransposed))
                {
                    try
                    {
                        // DalamudApi.PluginLog.Verbose($"[MidiClockTick] buffer: {CurrentBufferIndex} {midiEvent} Track: {trackIndex}");
                        PlayMidiEvent(midiEvent, trackIndex, false);
                    }
                    catch (Exception exception)
                    {
                        DalamudApi.PluginLog.Error(exception, "exception in dequeue tick method");
                    }
                }
            }

            var liveSlot = LiveEventsBuffer[idx];
            while (liveSlot.TryDequeue(out var live))
            {
                try
                {
                    PlayMidiEvent(live.Item1, 0, true, live.Transpose);
                }
                catch (Exception exception)
                {
                    DalamudApi.PluginLog.Error(exception, "exception playing a live event");
                }
            }
        }
        catch (Exception exception)
        {
            DalamudApi.PluginLog.Error(exception, "error when dequeuing midi event");
        }

        Interlocked.Increment(ref _currentBufferIndex);
        if (Interlocked.Read(ref _currentBufferIndex) >= BufferLength)
            Interlocked.Exchange(ref _currentBufferIndex, 0);
    }

    public void QueuePlaybackMidiEvent(MidiEvent midiEvent, MidiPlaybackMetaData metadata)
    {
        var trackIndex = metadata.TrackIndex;

        int delayMs;
        if (midiEvent is not NoteEvent noteEvent)
        {
            delayMs = _timing.GetCompensation(PerformanceState.CurrentInstrumentWithTone, -1);
        }
        else
        {
            delayMs = _timing.GetCompensation(PerformanceState.CurrentInstrumentWithTone, GetNoteNumberTranslatedByTrack(noteEvent.NoteNumber, trackIndex));

            if (midiEvent is NoteOnEvent noteOn)
            {
                // Snapshot the current state - volatile read is atomic for references.
                var prev = _lastNoteOn;
                //same track and same time (chord detection)
                if (prev.Metadata.TrackIndex == metadata.TrackIndex && prev.Metadata.Time == metadata.Time)
                {
                    var eventValueTransposed = metadata.EventValueTransposed;
                    var lastEventValueTransposed = prev.Metadata.EventValueTransposed;
                    DalamudApi.PluginLog.Debug($"Chord note t{metadata.Time,6}/{prev.Metadata.Time,-6} noteNumber:{noteOn.NoteNumber} delay:{delayMs}/{prev.DelayMs} eventValue:{eventValueTransposed}/{lastEventValueTransposed}");
                    //new note delay is > previous delay
                    if (delayMs < prev.DelayMs && eventValueTransposed > lastEventValueTransposed
                        || delayMs > prev.DelayMs && eventValueTransposed < lastEventValueTransposed)
                    {
                        //new note is lower than previous note
                        DalamudApi.PluginLog.Warning($"Correct delayms from {delayMs} -> {prev.DelayMs}");
                        delayMs = prev.DelayMs;
                    }
                }
                // Atomic reference write - no lock needed.
                _lastNoteOn = new LastNoteOnState(metadata, delayMs);
            }
        }

        // Capture the buffer index *inside* the lock so the ticker cannot
        // advance past this slot between the snapshot and the Add.
        var delayedBufferIndex = (Interlocked.Read(ref _currentBufferIndex) + delayMs + 1) % BufferLength;

        // DalamudApi.PluginLog.Verbose($"[enqueue] ti{metadata.Time} dt{midiEvent.DeltaTime} event {midiEvent} to: {CurrentBufferIndex}+{delayMs}={delayedBufferIndex} ({EnsembleTiming.CompensationMax - delayMs})");
        MidiEventsBuffer[delayedBufferIndex].Enqueue((midiEvent, metadata));
    }

    private struct ChannelState
    {
        public SevenBitNumber Program { get; set; }

        public ChannelState(SevenBitNumber? program)
        {
            this.Program = program ?? SevenBitNumber.MinValue;
        }
    }

    private readonly ChannelState[] Channels;

    private FourBitNumber CurrentChannel;

    public void ResetChannelStates()
    {
        for (var i = 0; i < Channels.Length; i++)
        {
            Channels[i].Program = SevenBitNumber.MinValue;
        }
    }

    event EventHandler<MidiEventSentEventArgs>? IOutputDevice.EventSent
    {
        add { }
        remove { }
    }

    public void PrepareForEventsSending()
    {
    }

    [Obsolete("Use SendEventWithMetadata Instead", true)]
    public void SendEvent(MidiEvent midiEvent)
    {
    }

    public bool SendEventWithMetadata(MidiEvent midiEvent, object metadata)
    {
        if (IsDisposed) return false;
        if (!AgentPerformanceMode.IsInPerformanceMode) return false;

        switch (metadata)
        {
            case MidiDeviceMetaData:
                return PlayMidiEvent(midiEvent, 0, true);

            case LiveInputMetaData live:
                return PlayMidiEvent(midiEvent, 0, true, live.Transpose);

            case MidiPlaybackMetaData midiPlaybackMeta:
                // Capture once to avoid a teardown race: the session's playback or its
                // TrackInfos can be nulled on the main thread while the playback engine
                // still fires final events (e.g. InterruptNotesOnStop NoteOffs).
                var bardPlayback = _session.Current;
                var trackInfos = bardPlayback?.TrackInfos;
                if (trackInfos == null) return false;
                if (trackInfos[midiPlaybackMeta.TrackIndex].IsEnabled(_config.TrackStatus) != true)
                    return false;
                if (_timing.IsRunning)
                {
                    QueuePlaybackMidiEvent(midiEvent, midiPlaybackMeta);
                    return true;
                }
                if (midiEvent is NoteOnEvent soloNote && !PrepareSoloInstrument(soloNote, midiPlaybackMeta))
                    return false;
                return PlayMidiEvent(midiEvent, midiPlaybackMeta.TrackIndex, false);
        }

        return false;
    }

    /// <summary>
    /// With the instrument switch of solo playback: false when the note is left out, or when its instrument is not held yet.
    /// </summary>
    private bool PrepareSoloInstrument(NoteOnEvent note, MidiPlaybackMetaData metadata)
    {
        if (_soloInstruments.Active is not { } plan)
            return true;
        if (!plan.TryGetInstrument(metadata.TrackIndex, metadata.Time, note.NoteNumber, out var instrument))
            return false;
        if (instrument == 0)
            return true;
        if (!InstrumentSwitchPlanner.CanShareInstrument(PerformanceState.CurrentInstrument, instrument))
            return false;
        // The guitars are one instrument in the hand; the other tone modes choose the tone when the note is played
        if (_config.GuitarToneMode == GuitarToneMode.Off && GuitarInstruments.IsGuitar(instrument) && AgentPerformanceMode.CurrentGroupTone != GuitarInstruments.GetTone(instrument))
            Playlib.GuitarSwitchTone(GuitarInstruments.GetTone(instrument));
        return true;
    }

    /// <summary>
    /// Plays a live input event <paramref name="delayMs"/> from now, through the same path as the device
    /// (slot transpose, then global transpose and range). In an ensemble the instrument compensation is added,
    /// as for playback, so the instruments stay aligned. The note-ons with the same <paramref name="timestampMs"/> are
    /// a chord: they are never reordered, whatever the compensation of each note.
    /// </summary>
    public bool QueueLiveEvent(MidiEvent midiEvent, int transpose, int delayMs, bool compensate, double timestampMs)
    {
        if (IsDisposed) return false;
        if (!AgentPerformanceMode.IsInPerformanceMode) return false;

        if (compensate && _timing.IsRunning)
        {
            var note = midiEvent is NoteEvent noteEvent ? GetNoteNumberTranslated(noteEvent.NoteNumber + transpose) : -1;
            delayMs += _timing.GetCompensation(PerformanceState.CurrentInstrumentWithTone, note);
        }

        if (compensate && midiEvent is NoteOnEvent)
        {
            var now = LiveInput.LiveRouter.NowMs;
            var last = _lastLiveNoteOn;
            if (last != null && last.TimestampMs == timestampMs)
                delayMs = Math.Max(delayMs, (int)Math.Ceiling(last.PlayAtMs - now));
            _lastLiveNoteOn = new LastLiveNoteOn(timestampMs, now + delayMs);
        }

        delayMs = Math.Clamp(delayMs, 0, MaxLiveDelayMs);
        if (delayMs == 0)
            return PlayMidiEvent(midiEvent, 0, true, transpose);

        var slotIndex = (Interlocked.Read(ref _currentBufferIndex) + delayMs + 1) % BufferLength;
        LiveEventsBuffer[slotIndex].Enqueue((midiEvent, transpose));
        return true;
    }

    /// <summary>Releases the key this client holds, if any (live stop, panic).</summary>
    public unsafe void ReleaseHeldKey()
    {
        if (IsDisposed) return;
        var agentPerformance = AgentPerformanceMode.Instance();
        if (agentPerformance == null || agentPerformance->CurrentPressingNote == AgentPerformanceMode.NoNotePressed) return;
        KeyUp(agentPerformance->CurrentPressingNote - AgentPerformanceMode.KeyNoteBase);
    }

    /// <summary>
    /// Presses exactly this performance key (0-36): no transpose, range or tone setting applies.
    /// <paramref name="guitarTone"/> is changed first when a guitar plays another one.
    /// </summary>
    public bool PressKey(int key, int guitarTone)
    {
        if (IsDisposed || !AgentPerformanceMode.IsInPerformanceMode) return false;
        if (PerformanceState.PlayingGuitar && AgentPerformanceMode.CurrentGroupTone != guitarTone)
            Playlib.GuitarSwitchTone(guitarTone);
        return KeyDown(key);
    }

    /// <summary>Releases a key pressed with <see cref="PressKey"/>, unless another one took its place.</summary>
    public void ReleaseKey(int key)
    {
        if (!IsDisposed && AgentPerformanceMode.IsInPerformanceMode)
            KeyUp(key);
    }

    /// <summary>Drops the live events still waiting in the buffer.</summary>
    public void ClearLiveEvents()
    {
        foreach (var slot in LiveEventsBuffer)
        {
            while (slot.TryDequeue(out _)) { }
        }
    }

    private bool PlayMidiEvent(MidiEvent midiEvent, int trackIndex, bool isDevice, int deviceTranspose = 0)
    {
        if (IsDisposed) return false;

        // Snapshot to avoid teardown races between the playback thread and the main thread.
        var currentPlayback = _session.Current;
        // Device and live events have no track: the loaded song's track settings do not apply to them.
        var trackInfos = isDevice ? null : currentPlayback?.TrackInfos;

        switch (midiEvent)
        {
            case ProgramChangeEvent programChangeEvent:
                if (trackInfos != null && trackInfos[trackIndex].IsProgramElectricGuitar && _config.GuitarToneMode == GuitarToneMode.ProgramElectricGuitarMode)
                    Channels[programChangeEvent.Channel].Program = programChangeEvent.ProgramNumber;
                else
                    ProcessProgramChange(programChangeEvent);
                break;
            case NoteEvent noteEvent:
                var noteNum = isDevice ? GetNoteNumberTranslated(noteEvent.NoteNumber + deviceTranspose) : GetNoteNumberTranslatedByTrack(noteEvent.NoteNumber, trackIndex);
                if (noteNum is < 0 or > 36) return false;

                if (PerformanceState.PlayingGuitar)
                {
                    if (trackInfos != null && currentPlayback.IsLoaded && trackInfos[trackIndex].IsProgramElectricGuitar && _config.GuitarToneMode == GuitarToneMode.ProgramElectricGuitarMode)
                    {
                        ApplyToneByChannel(noteEvent.Channel);
                    }
                    else
                    {
                        switch (_config.GuitarToneMode)
                        {
                            case GuitarToneMode.Off:
                                break;
                            case GuitarToneMode.Standard:
                            case GuitarToneMode.Simple:
                                {
                                    ApplyToneByChannel(noteEvent.Channel);
                                    break;
                                }
                            case GuitarToneMode.OverrideByTrack when !isDevice:
                                {
                                    ApplyToneByTrack(trackIndex);
                                    break;
                                }
                        }
                    }
                }

                return noteEvent switch
                {
                    NoteOnEvent => KeyDown(noteNum),
                    NoteOffEvent => KeyUp(noteNum),
                    _ => false,
                };
        }

        return false;
    }

    private unsafe bool KeyUp(int noteNum)
    {
        var agentPerformance = AgentPerformanceMode.Instance();
        // not holding same note skip
        if (agentPerformance->CurrentPressingNote - AgentPerformanceMode.KeyNoteBase != noteNum)
        {
            // DalamudApi.PluginLog.Verbose($"[SkipKUp] {noteNum} != {agentPerformance->CurrentPressingNote - AgentPerformanceMode.KeyNoteBase}");
            return true;
        }

        // only release a key when it been pressing
        if (Playlib.ReleaseKey(noteNum))
        {
            // DalamudApi.PluginLog.Debug($"[KeyUp  ] {noteNum}");
            agentPerformance->CurrentPressingNote = AgentPerformanceMode.NoNotePressed;
            KeyChanged?.Invoke(noteNum, false);
            return true;
        }

        return false;
    }

    private unsafe bool KeyDown(int noteNum)
    {
        var agentPerformance = AgentPerformanceMode.Instance();
        //currently holding the same note?
        if (agentPerformance->CurrentPressingNote - AgentPerformanceMode.KeyNoteBase == noteNum)
        {
            // release repeated note in order to press it again
            if (Playlib.ReleaseKey(noteNum))
            {
                agentPerformance->CurrentPressingNote = AgentPerformanceMode.NoNotePressed;
                KeyChanged?.Invoke(noteNum, false);
                // DalamudApi.PluginLog.Verbose($"[ReKeyUp] {noteNum}");
            }
        }

        if (Playlib.PressKey(noteNum, ref agentPerformance->NoteOffset, ref agentPerformance->OctaveOffset))
        {
            agentPerformance->CurrentPressingNote = noteNum + AgentPerformanceMode.KeyNoteBase;
            KeyChanged?.Invoke(noteNum, true);
            // DalamudApi.PluginLog.Debug($"[KeyDown] {noteNum}");
            return true;
        }

        return false;
    }

    private void ApplyToneByTrack(int trackIndex)
    {
        int tone = _config.TrackStatus[trackIndex].Tone;
        // Solo: the guitar chosen for the track. A track of another instrument keeps the tone as it is
        if (!_timing.IsRunning && _session.Current is { TrackInfos: { } infos } playback && trackIndex < infos.Length)
        {
            tone = GuitarInstruments.GetTone(playback.GetTrackInstrumentId(trackIndex));
            if (tone < 0) return;
        }

        Playlib.GuitarSwitchTone(tone);
    }

    private void ApplyToneByChannel(FourBitNumber channel)
    {
        CurrentChannel = channel;
        if (!TryGetToneFromProgram(Channels[channel].Program, out var tone)) return;
        Playlib.GuitarSwitchTone(tone);
    }

    private void ProcessProgramChange(ProgramChangeEvent programChangeEvent)
    {
        switch (_config.GuitarToneMode)
        {
            case GuitarToneMode.Off:
                break;
            case GuitarToneMode.Standard:
                Channels[programChangeEvent.Channel].Program = programChangeEvent.ProgramNumber;
                break;
            case GuitarToneMode.Simple:
                for (var i = 0; i < Channels.Length; i++)
                {
                    Channels[i].Program = programChangeEvent.ProgramNumber;
                }
                break;
            case GuitarToneMode.OverrideByTrack:
            case GuitarToneMode.ProgramElectricGuitarMode:
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
        return;
    }

    private static bool TryGetToneFromProgram(SevenBitNumber program, out int tone)
        => GuitarToneProgramResolver.TryResolveToneFromProgram(program, out tone);

    static string GetNoteName(NoteEvent note) => $"{note.GetNoteName().ToString().Replace("Sharp", "#")}{note.GetNoteOctave()}";

    public int GetNoteNumberTranslatedByTrack(int noteNumber, int trackIndex)
    {
        noteNumber += _config.TrackStatus[trackIndex].Transpose;
        return GetNoteNumberTranslated(noteNumber);
    }

    private int GetNoteNumberTranslated(int noteNumber)
        => TrackInfo.TranslateNoteNumber(noteNumber, _config.TransposeGlobal, _config.AdaptNotesOOR);

    private bool IsDisposed;
    private void ReleaseUnmanagedResources()
    {
        PlaybackTicker.Ticked -= PlaybackTickerTicked;
        PlaybackTicker.Stop();
        PlaybackTicker.Dispose();
        IsDisposed = true;
    }

    public void Dispose()
    {
        ReleaseUnmanagedResources();
        GC.SuppressFinalize(this);
    }

    ~BardPlayDevice()
    {
        ReleaseUnmanagedResources();
    }
}
