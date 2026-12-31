using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Util.MidiPreprocessor;

namespace MidiBard.BardSync;

/// <summary>A note of a performer. Times are played time: the speed is already applied.</summary>
/// <param name="TimeMs">From the start of the song, attack compensation included.</param>
/// <param name="LengthMs">How long the key is held.</param>
/// <param name="Slot">Slot of the song's grid (<see cref="SyncTiming.GetSlot"/>).</param>
/// <param name="Key">Performance key, 0-36.</param>
/// <param name="Instrument">Instrument it is written for.</param>
internal readonly record struct SyncNote(double TimeMs, double LengthMs, int Slot, int Key, uint Instrument);

/// <summary>What one performer plays.</summary>
/// <param name="Notes">In the order they are played.</param>
/// <param name="Switches">Instrument changes, in time order.</param>
/// <param name="Unplayable">Notes left out: no time to change the instrument for them, or no instrument chosen.</param>
internal sealed record SyncPart(IReadOnlyList<SyncNote> Notes, IReadOnlyList<InstrumentSwitch> Switches, int Unplayable)
{
    public static readonly SyncPart Empty = new([], [], 0);

    /// <summary>The instrument to hold at a position of the song; 0 when there is nothing to play.</summary>
    public uint InstrumentAt(double positionMs)
    {
        var instrument = Notes.Count > 0 ? Notes[0].Instrument : 0;
        foreach (var change in Switches.TakeWhile(s => s.AtMs <= positionMs))
            instrument = change.Instrument;
        return instrument;
    }

    /// <summary>How many of the <see cref="Switches"/> are behind a position of the song.</summary>
    public int CountSwitches(double positionMs) => Switches.TakeWhile(s => s.AtMs <= positionMs).Count();
}

internal sealed record SyncScoreTrack(int Index, string Name, int NoteCount, TrackInfo Info);

/// <summary>A song read with the settings of the session: every client gets the same tracks and times.</summary>
internal sealed class SyncScore
{
    private const int HighestKey = 36;

    private readonly SyncSongSettings _settings;
    private readonly TempoMap _tempoMap;
    private readonly TrackChunk[] _chunks;

    /// <param name="file">Changed by the settings: read it again for another score.</param>
    /// <param name="settings">What changes the notes.</param>
    public SyncScore(MidiFile file, SyncSongSettings settings)
    {
        // The same steps, in the same order, as BardPlayback.PreparePlaybackData
        _settings = settings;
        if (settings.AntiStack != AntiStackType.Off)
            file = MidiPreprocessor.RemoveStackedNotes(file, settings.AntiStack);
        if (settings.Align)
            file = MidiPreprocessor.RealignMidiFile(file, settings.AlignOffset);
        _tempoMap = file.GetTempoMap();
        _chunks = MidiPreprocessor.ProcessTracks(
            file.GetTrackChunks().Where(c => c.Events.Any(e => e is NoteOnEvent)).ToArray(), _tempoMap);

        Tracks = _chunks.Select((chunk, index) =>
        {
            var name = chunk.Events.OfType<SequenceTrackNameEvent>().FirstOrDefault()?.Text.Replace("\0", "").Trim() ?? "Untitled";
            return new SyncScoreTrack(index, name, chunk.GetNotes().Count, new TrackInfo { Index = index, TrackName = name });
        }).ToList();
        DurationMs = _chunks.SelectMany(c => c.GetNotes()).Select(n => PlayedMs(n.EndTime)).DefaultIfEmpty().Max();
    }

    public IReadOnlyList<SyncScoreTrack> Tracks { get; }

    /// <summary>End of the last note, in played time.</summary>
    public double DurationMs { get; }

    /// <summary>The first note of these tracks from a position on; the position itself when there is none.</summary>
    public double GetFirstNoteMs(IEnumerable<SyncTrack> tracks, double positionMs)
        => tracks.Where(t => t.Cid != 0 && t.Instrument != 0 && t.Index >= 0 && t.Index < _chunks.Length)
            .SelectMany(t => _chunks[t.Index].GetNotes())
            .Select(n => PlayedMs(n.Time))
            .Where(time => time >= positionMs)
            .DefaultIfEmpty(positionMs)
            .Min();

    /// <summary>What the performer with these tracks plays.</summary>
    /// <param name="part">Its tracks (<see cref="SyncSession.GetPart"/>).</param>
    /// <param name="getCompensation">Delay of a key of an instrument, in ms.</param>
    public SyncPart Compile(IReadOnlyList<SyncTrack> part, Func<uint, int, int> getCompensation)
    {
        var written = part
            .Where(t => t.Index >= 0 && t.Index < _chunks.Length)
            .SelectMany(t => _chunks[t.Index].GetNotes().Select(n => (
                TimeMs: PlayedMs(n.Time),
                EndMs: PlayedMs(n.EndTime),
                Key: GetKey(n.NoteNumber, t.Transpose),
                t.Instrument)))
            .Where(n => n.Key is >= 0 and <= HighestKey)
            // Chords go from low to high
            .OrderBy(n => n.TimeMs).ThenBy(n => n.Key)
            .ToList();

        // When each note is due. The compensation differs between notes: it must not swap two of them
        List<(double TimeMs, double LengthMs, uint Instrument)> due = [];
        List<int> keys = [];
        foreach (var note in written.Where(n => n.Instrument != 0))
        {
            var time = note.TimeMs + (_settings.Compensate ? getCompensation(note.Instrument, note.Key) : 0);
            due.Add((due.Count > 0 ? Math.Max(time, due[^1].TimeMs) : time, note.EndMs - note.TimeMs, note.Instrument));
            keys.Add(note.Key);
        }

        var (played, switches) = InstrumentSwitchPlanner.Plan(due, _settings.SwitchMs);
        List<SyncNote> notes = [];
        foreach (var i in played)
        {
            var (time, length, instrument) = due[i];
            var slot = SyncTiming.GetSlot(time);
            // A slot holds one note: the second one of a chord or a fast run takes the next slot
            if (notes.Count > 0)
                slot = Math.Max(notes[^1].Slot, Math.Min(Math.Max(slot, notes[^1].Slot + 1), slot + 1));
            notes.Add(new SyncNote(time, length, slot, keys[i], instrument));
        }

        return new SyncPart(notes, switches, written.Count - notes.Count);
    }

    private int GetKey(int midiNote, int transpose)
        => TrackInfo.TranslateNoteNumber(midiNote + transpose, _settings.Transpose, _settings.AdaptOutOfRange);

    private double PlayedMs(long ticks)
        => TimeConverter.ConvertTo<MetricTimeSpan>(ticks, _tempoMap).TotalMicroseconds / 1000.0 / _settings.Speed;
}
