using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl;
using MidiBard.Control.MidiControl.PlaybackInstance;

namespace MidiBard.Control.SoloInstruments;

/// <summary>
/// The <see cref="SoloInstrumentPlan"/> of the loaded song, made again when something that changes it does: the enabled
/// tracks, a transpose, the speed... Can be asked from any thread.
/// </summary>
internal sealed class SoloInstrumentPlans(Configuration config, PlaybackSession session)
{
    private const int HighestKey = 36;

    private readonly object _lock = new();
    private BardPlayback? _playback;
    private int _settings;
    private SoloInstrumentPlan? _plan;

    private volatile SoloInstrumentPlan? _active;

    /// <summary>The plan the playback follows now; null when notes are played with whatever is held.</summary>
    public SoloInstrumentPlan? Active
    {
        get => _active;
        internal set => _active = value;
    }

    /// <summary>The plan of the loaded song; null when the option is off, no song is loaded or no track has an instrument.</summary>
    public SoloInstrumentPlan? GetPlan()
    {
        var playback = session.Current;
        if (config.SoloInstrumentSwitch == SoloInstrumentSwitch.Off || playback is not { IsLoaded: true, TrackChunks: { } chunks, TrackInfos: { } infos, TempoMap: { } tempoMap })
            return null;

        var byProgram = config.SoloInstrumentSwitch == SoloInstrumentSwitch.ByProgramChange && !config.ForceDefaultInstrument;
        var tracks = infos
            .Where(t => t.IsEnabled(config.TrackStatus))
            .Select(t => (t.Index, config.TrackStatus[t.Index].Transpose, Instrument: playback.GetTrackInstrumentId(t.Index),
                // The instrument picked by hand is for the whole track
                Programs: byProgram && playback.PickedInstruments.ElementAtOrDefault(t.Index) == null ? playback.GetProgramInstruments(t.Index) : null))
            .ToList();
        var (transpose, adapt, speed) = (config.TransposeGlobal, config.AdaptNotesOOR, playback.Speed);

        var hash = new HashCode();
        hash.Add((transpose, adapt, speed));
        foreach (var track in tracks)
            hash.Add(track);
        var settings = hash.ToHashCode();

        lock (_lock)
        {
            if (!ReferenceEquals(playback, _playback) || settings != _settings)
            {
                var plan = new SoloInstrumentPlan(GetNotes(chunks, tracks, tempoMap, speed,
                    (note, trackTranspose) => TrackInfo.TranslateNoteNumber(note + trackTranspose, transpose, adapt)));
                _plan = plan.InstrumentAt(0) != 0 ? plan : null;
                (_playback, _settings) = (playback, settings);
            }

            return _plan;
        }
    }

    internal static List<SoloInstrumentNote> GetNotes(
        IReadOnlyList<TrackChunk> chunks,
        IEnumerable<(int Index, int Transpose, uint Instrument, ProgramInstruments? Programs)> tracks,
        TempoMap tempoMap,
        double speed,
        Func<int, int, int> getKey)
    {
        List<(int Key, SoloInstrumentNote Note)> notes = [];
        foreach (var (index, transpose, trackInstrument, programs) in tracks)
        {
            foreach (var note in chunks[index].GetNotes())
            {
                var key = getKey(note.NoteNumber, transpose);
                if (key is < 0 or > HighestKey)
                    continue;
                var start = PlayedMs(note.Time);
                notes.Add((key, new SoloInstrumentNote(start, PlayedMs(note.EndTime) - start, index, note.Time, note.NoteNumber,
                    programs?.GetInstrument(note.Channel, note.Time, trackInstrument) ?? trackInstrument)));
            }
        }

        // Chords go from low to high
        return notes.OrderBy(n => n.Note.TimeMs).ThenBy(n => n.Key).Select(n => n.Note).ToList();

        double PlayedMs(long ticks) => TimeConverter.ConvertTo<MetricTimeSpan>(ticks, tempoMap).TotalMicroseconds / 1000.0 / speed;
    }
}
