using System;
using System.Linq;
using System.Threading;

using Melanchall.DryWetMidi.Core;

namespace MidiBard.LiveInput;

/// <summary>Live input counters and the Host → client delay, for the debug section of the Live Input window.</summary>
internal sealed class LiveInputStats
{
    private const int LatencySamples = 256;
    private readonly double[] _latencies = new double[LatencySamples];
    private int _latencyCount;
    private int _latencyNext;
    private readonly object _gate = new();

    private long _received, _played, _filtered, _gated, _late;

    public long Received => Interlocked.Read(ref _received);
    public long Played => Interlocked.Read(ref _played);
    /// <summary>Events no own slot accepts.</summary>
    public long Filtered => Interlocked.Read(ref _filtered);
    /// <summary>Ensemble: events before the ensemble started.</summary>
    public long Gated => Interlocked.Read(ref _gated);
    /// <summary>Events that arrived after their play time (played at once).</summary>
    public long Late => Interlocked.Read(ref _late);

    public void CountReceived() => Interlocked.Increment(ref _received);
    public void CountPlayed() => Interlocked.Increment(ref _played);
    public void CountFiltered() => Interlocked.Increment(ref _filtered);
    public void CountGated() => Interlocked.Increment(ref _gated);
    public void CountLate() => Interlocked.Increment(ref _late);

    public void AddLatency(double ms)
    {
        lock (_gate)
        {
            _latencies[_latencyNext] = ms;
            _latencyNext = (_latencyNext + 1) % LatencySamples;
            _latencyCount = Math.Min(_latencyCount + 1, LatencySamples);
        }
    }

    /// <summary>Host → this client delay percentiles (ms) over the last events; null before any event from another client.</summary>
    public (double P50, double P99, double Max)? Latency()
    {
        double[] samples;
        lock (_gate)
        {
            if (_latencyCount == 0) return null;
            samples = _latencies.Take(_latencyCount).OrderBy(x => x).ToArray();
        }
        return (Percentile(samples, 0.5), Percentile(samples, 0.99), samples[^1]);
    }

    internal static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        var index = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    public void Reset()
    {
        lock (_gate)
        {
            _latencyCount = 0;
            _latencyNext = 0;
        }
        Interlocked.Exchange(ref _received, 0);
        Interlocked.Exchange(ref _played, 0);
        Interlocked.Exchange(ref _filtered, 0);
        Interlocked.Exchange(ref _gated, 0);
        Interlocked.Exchange(ref _late, 0);
    }
}

/// <summary>The notes held on the Host's source and the last activity of each slot, for the visual keyboard and the slot lights.</summary>
internal sealed class LiveKeyboardMonitor
{
    private readonly bool[] _held = new bool[128];
    private readonly int[] _heldChannel = new int[128];
    private readonly double[] _slotActivity = new double[64];

    public bool IsHeld(int note) => note is >= 0 and < 128 && Volatile.Read(ref _held[note]);

    /// <summary>The MIDI channel (0-15) the held <paramref name="note"/> came on.</summary>
    public int HeldChannel(int note) => note is >= 0 and < 128 ? Volatile.Read(ref _heldChannel[note]) : 0;

    /// <summary>Milliseconds (<see cref="LiveRouter.NowMs"/>) of the last note that slot <paramref name="index"/> accepted.</summary>
    public double LastSlotActivity(int index) => index is >= 0 and < 64 ? Volatile.Read(ref _slotActivity[index]) : 0;

    private long _lastNoteOn = -1; // (sequence << 8) | note

    /// <summary>The last note pressed on the source, with a counter that changes on every press; null before any.</summary>
    public (int Note, long Count)? LastNoteOn
    {
        get
        {
            var value = Interlocked.Read(ref _lastNoteOn);
            return value < 0 ? null : ((int)(value & 0xFF), value >> 8);
        }
    }

    private long _noteOnCount;

    public void Observe(MidiEvent midiEvent)
    {
        switch (midiEvent)
        {
            case NoteOnEvent on when on.Velocity > 0:
                Volatile.Write(ref _heldChannel[on.NoteNumber], on.Channel);
                Volatile.Write(ref _held[on.NoteNumber], true);
                Interlocked.Exchange(ref _lastNoteOn, (Interlocked.Increment(ref _noteOnCount) << 8) | (byte)on.NoteNumber);
                break;
            case NoteOnEvent on:
                Volatile.Write(ref _held[on.NoteNumber], false);
                break;
            case NoteOffEvent off:
                Volatile.Write(ref _held[off.NoteNumber], false);
                break;
        }
    }

    /// <summary>Lights the slot that got a note of a chord.</summary>
    public void MarkSlot(int index)
    {
        if (index >= 0 && index < _slotActivity.Length)
            Volatile.Write(ref _slotActivity[index], LiveRouter.NowMs);
    }

    /// <summary>Lights the slots (of every character) that play <paramref name="midiEvent"/> as it arrives.</summary>
    public void MarkSlots(LiveRoutingPreset? preset, MidiEvent midiEvent)
    {
        if (preset == null || midiEvent is not NoteOnEvent note) return;
        var now = LiveRouter.NowMs;
        for (var i = 0; i < preset.Slots.Count && i < _slotActivity.Length; i++)
        {
            if (LiveRouter.AcceptsDirect(preset.Slots[i], note))
                Volatile.Write(ref _slotActivity[i], now);
        }
    }

    public void Clear()
    {
        for (var i = 0; i < _held.Length; i++)
            Volatile.Write(ref _held[i], false);
    }
}
