using System.Collections.Generic;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

namespace MidiBard;

/// <summary>A program change that happens while a track plays.</summary>
/// <param name="Instrument">The game's instrument for the program, 0 when it has none.</param>
internal readonly record struct PianoRollProgramChange(int Track, double Seconds, byte Program, uint Instrument);

internal static class PianoRollProgramChanges
{
    /// <summary>
    /// The program changes of a track after its first note. The ones before it only choose the program the track starts
    /// with, and one that repeats the program of its channel changes nothing.
    /// </summary>
    public static List<(long Tick, byte Program)> Find(TrackChunk chunk)
    {
        var result = new List<(long, byte)>();
        var programs = new Dictionary<int, byte>();
        long? firstNote = null;

        foreach (var timed in chunk.GetTimedEvents())
        {
            switch (timed.Event)
            {
                case NoteOnEvent noteOn when noteOn.Velocity > 0:
                    firstNote ??= timed.Time;
                    break;
                case ProgramChangeEvent change:
                    byte program = change.ProgramNumber;
                    var repeated = programs.TryGetValue(change.Channel, out var current) && current == program;
                    programs[change.Channel] = program;
                    // written after the first note of the same tick, it is still the one the track starts with
                    if (!repeated && firstNote < timed.Time)
                        result.Add((timed.Time, program));
                    break;
            }
        }

        return result;
    }
}
