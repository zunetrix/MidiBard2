using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl;
using MidiBard.Util;

namespace MidiBard.Control.SoloInstruments;

/// <summary>
/// The instrument of each note of a track by its MIDI program changes. They count for their channel inside their own track:
/// many files have every track on the same channel. Until a program that the game has an instrument for, and always on the
/// drum channel or on a track named after a drum, the note keeps the track's instrument.
/// </summary>
internal sealed class ProgramInstruments
{
    private const int DrumChannel = 9;

    private readonly Dictionary<int, List<(long Tick, uint Instrument)>> _changes = [];

    /// <param name="chunk">The track.</param>
    /// <param name="resolve">Instrument of a program, 0 when the game has none for it (<see cref="Resolve"/>).</param>
    public ProgramInstruments(TrackChunk chunk, Func<SevenBitNumber, uint> resolve)
    {
        foreach (var timed in chunk.GetTimedEvents())
        {
            if (timed.Event is not ProgramChangeEvent change || change.Channel == DrumChannel)
                continue;
            if (!_changes.TryGetValue(change.Channel, out var changes))
                _changes[change.Channel] = changes = [];
            changes.Add((timed.Time, resolve(change.ProgramNumber)));
        }
    }

    /// <summary>The instruments of the program changes, in time order, each once.</summary>
    public IEnumerable<uint> Instruments
        => _changes.Values.SelectMany(c => c).OrderBy(c => c.Tick).Select(c => c.Instrument).Where(i => i != 0).Distinct();

    /// <summary>The program changes do not count on a track that plays a drum.</summary>
    public static bool IsDrum(uint instrument) => instrument is >= PerformInstruments.Timpani and <= PerformInstruments.Cymbal;

    /// <param name="channel">Channel of the note.</param>
    /// <param name="tick">MIDI time of the note.</param>
    /// <param name="trackInstrument">Instrument of the track, 0 for none.</param>
    public uint GetInstrument(int channel, long tick, uint trackInstrument)
    {
        if (IsDrum(trackInstrument) || !_changes.TryGetValue(channel, out var changes))
            return trackInstrument;
        var instrument = changes.LastOrDefault(c => c.Tick <= tick).Instrument;
        return instrument != 0 ? instrument : trackInstrument;
    }

    /// <summary>The game's own table: each instrument has a MIDI program (harp 47, clarinet 72, piano 1...).</summary>
    public static uint Resolve(SevenBitNumber program)
    {
        if (InstrumentHelper.ProgramInstruments != null && InstrumentHelper.ProgramInstruments.TryGetValue(program, out var instrument) && instrument != 0)
            return instrument;
        return GuitarToneProgramResolver.TryResolveInstrumentFromProgram(program, out var guitar) ? guitar : 0;
    }
}
