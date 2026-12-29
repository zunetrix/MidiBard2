using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Util.MidiPreprocessor;

namespace MidiBard.SoloSync;

/// <summary>A note of a performer. Times are played time: the speed is already applied.</summary>
/// <param name="TimeMs">From the start of the song, attack compensation included.</param>
/// <param name="LengthMs">How long the key is held.</param>
/// <param name="Slot">Slot of the song's grid (<see cref="SoloTiming.GetSlot"/>).</param>
/// <param name="Key">Performance key, 0-36.</param>
/// <param name="Instrument">Instrument it is written for.</param>
internal readonly record struct SoloNote(double TimeMs, double LengthMs, int Slot, int Key, uint Instrument);

internal sealed record SoloScoreTrack(int Index, string Name, int NoteCount, TrackInfo Info);

/// <summary>A song read with the settings of the session: every client gets the same tracks and times.</summary>
internal sealed class SoloScore
{
    private const int HighestKey = 36;

    private readonly SoloSongSettings _settings;
    private readonly TempoMap _tempoMap;
    private readonly TrackChunk[] _chunks;

    /// <param name="file">Changed by the settings: read it again for another score.</param>
    /// <param name="settings">What changes the notes.</param>
    public SoloScore(MidiFile file, SoloSongSettings settings)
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
            return new SoloScoreTrack(index, name, chunk.GetNotes().Count, new TrackInfo { Index = index, TrackName = name });
        }).ToList();
        DurationMs = _chunks.SelectMany(c => c.GetNotes()).Select(n => PlayedMs(n.EndTime)).DefaultIfEmpty().Max();
    }

    public IReadOnlyList<SoloScoreTrack> Tracks { get; }

    /// <summary>End of the last note, in played time.</summary>
    public double DurationMs { get; }

    /// <summary>The notes of the performer that plays <paramref name="part"/>, in the order they are played.</summary>
    /// <param name="part">Its tracks (<see cref="SoloSession.GetPart"/>).</param>
    /// <param name="getCompensation">Delay of a key of an instrument, in ms.</param>
    public List<SoloNote> Compile(IReadOnlyList<SoloTrack> part, Func<uint, int, int> getCompensation)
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
            .OrderBy(n => n.TimeMs).ThenBy(n => n.Key);

        List<SoloNote> notes = [];
        foreach (var note in written)
        {
            // The compensation can differ inside one instrument: it must not swap two notes
            var time = note.TimeMs + (_settings.Compensate ? getCompensation(note.Instrument, note.Key) : 0);
            var slot = SoloTiming.GetSlot(time);
            if (notes.Count > 0)
            {
                time = Math.Max(time, notes[^1].TimeMs);
                // A slot holds one note: the second one of a chord or a fast run takes the next slot
                slot = Math.Max(notes[^1].Slot, Math.Min(Math.Max(slot, notes[^1].Slot + 1), slot + 1));
            }

            notes.Add(new SoloNote(time, note.EndMs - note.TimeMs, slot, note.Key, note.Instrument));
        }

        return notes;
    }

    private int GetKey(int midiNote, int transpose)
        => TrackInfo.TranslateNoteNumber(midiNote + transpose, _settings.Transpose, _settings.AdaptOutOfRange);

    private double PlayedMs(long ticks)
        => TimeConverter.ConvertTo<MetricTimeSpan>(ticks, _tempoMap).TotalMicroseconds / 1000.0 / _settings.Speed;
}
