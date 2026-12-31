using System.Collections.Generic;
using System.Linq;

using MidiBard.BardSync;

namespace MidiBard.Control.SoloInstruments;

/// <summary>A note of an enabled track that is in the range of the instruments.</summary>
/// <param name="TimeMs">Played time: the speed is already applied.</param>
/// <param name="LengthMs">Played time too.</param>
/// <param name="Track">Index of the track.</param>
/// <param name="Tick">MIDI time.</param>
/// <param name="Note">MIDI note number.</param>
/// <param name="Instrument">Instrument it is written for; 0 when nothing says which one.</param>
internal readonly record struct SoloInstrumentNote(double TimeMs, double LengthMs, int Track, long Tick, int Note, uint Instrument);

/// <summary>
/// Which instrument a solo player holds along the song, and the notes played with it. A note with no instrument of its own
/// is played with whatever is held.
/// </summary>
internal sealed class SoloInstrumentPlan
{
    /// <summary>Time a change takes, a bit over what was measured in game.</summary>
    private const double SwitchMs = 1500;

    private readonly Dictionary<(int Track, long Tick, int Note), uint> _played = [];
    private readonly uint _first;

    /// <param name="notes">In the order they are played.</param>
    public SoloInstrumentPlan(IReadOnlyList<SoloInstrumentNote> notes)
    {
        var written = notes.Where(n => n.Instrument != 0).ToList();
        var (played, switches) = InstrumentSwitchPlanner.Plan(written.Select(n => (n.TimeMs, n.LengthMs, n.Instrument)).ToList(), SwitchMs);

        foreach (var note in played.Select(i => written[i]).Concat(notes.Where(n => n.Instrument == 0)))
            _played[(note.Track, note.Tick, note.Note)] = note.Instrument;
        _first = played.Count > 0 ? written[played[0]].Instrument : 0;
        Switches = switches;
        LeftOut = written.Count - played.Count;
    }

    /// <summary>In time order, in played time.</summary>
    public IReadOnlyList<InstrumentSwitch> Switches { get; }

    /// <summary>Notes with no time to change the instrument for them.</summary>
    public int LeftOut { get; }

    /// <summary>The instrument to hold at a position (played time); 0 when no track has one.</summary>
    public uint InstrumentAt(double positionMs)
    {
        var instrument = _first;
        foreach (var change in Switches.TakeWhile(s => s.AtMs <= positionMs))
            instrument = change.Instrument;
        return instrument;
    }

    /// <summary>False when the note is left out. <paramref name="instrument"/> is 0 when any will do.</summary>
    public bool TryGetInstrument(int track, long tick, int note, out uint instrument)
        => _played.TryGetValue((track, tick, note), out instrument);
}
