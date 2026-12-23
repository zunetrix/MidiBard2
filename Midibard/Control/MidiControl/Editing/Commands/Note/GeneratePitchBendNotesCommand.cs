using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiNote = Melanchall.DryWetMidi.Interaction.Note;

namespace MidiBard.Control.MidiControl.Editing.Commands.Note;

[EditorOperation(
    "note.generate-pitch-bend-notes",
    "Generate Pitch-Bend Notes",
    Scope = EditorOperationScope.Note,
    MenuPath = "Note/Arrangement",
    RequiresSelectedTracks = true)]
public sealed class GeneratePitchBendNotesCommand
    : EditorOperationBase, IEditorCommand<GeneratePitchBendNotesCommandOptions, MidiForgeGeneratePitchBendNotesResult>
{
    public EditorCommandValidation Validate(EditorCommandContext context, GeneratePitchBendNotesCommandOptions options)
    {
        if (options.TrackIndices is null)
            return EditorCommandValidation.Failure("Choose at least one track.");

        return EditorCommandValidation.Success;
    }

    public EditorCommandResult<MidiForgeGeneratePitchBendNotesResult> Execute(
        EditorCommandContext context,
        GeneratePitchBendNotesCommandOptions commandOptions)
    {
        var file = context.File;
        var validTrackIndices = commandOptions.TrackIndices
            .Where(index => index >= 0 && index < file.Tracks.Count && !file.Tracks[index].IsConductorTrack)
            .Distinct()
            .OrderByDescending(index => index)
            .ToArray();

        var options = commandOptions.Options;
        var sourceTracks = 0;
        var createdTracks = 0;
        var replacedTracks = 0;
        var generatedNotes = 0;
        var skippedTracks = 0;

        foreach (var trackIndex in validTrackIndices)
        {
            var track = file.Tracks[trackIndex];
            var sourceChunk = track.CloneCurrentChunk();
            var notes = sourceChunk.GetNotes()
                .OrderBy(note => note.Time)
                .ThenBy(note => (byte)note.NoteNumber)
                .ToArray();
            var pitchBends = MidiForgePitchBendPrimitives.GetPitchBendSteps(sourceChunk);

            if (notes.Length == 0 || pitchBends.Count == 0)
            {
                skippedTracks++;
                continue;
            }

            var generatedTrackNotes = new List<MidiNote>();
            foreach (var note in notes)
                generatedTrackNotes.AddRange(GeneratePitchBendNotesForNote(
                    note,
                    pitchBends.GetValueOrDefault((byte)note.Channel, [])));

            if (generatedTrackNotes.Count == 0)
            {
                skippedTracks++;
                continue;
            }

            var generatedTrack = new EditableTrack(
                MidiForgeNotePrimitives.CreateTrackFromNotes(
                    sourceChunk,
                    $"{track.DisplayName} (Pitch Bend Notes)",
                    generatedTrackNotes,
                    includePitchBendEvents: false),
                0);

            sourceTracks++;
            generatedNotes += generatedTrackNotes.Count;

            if (options.DeleteOriginalTracks)
            {
                track.Dispose();
                file.Tracks[trackIndex] = generatedTrack;
                replacedTracks++;
            }
            else
            {
                file.Tracks.Insert(trackIndex + 1, generatedTrack);
                createdTracks++;
            }
        }

        var result = new MidiForgeGeneratePitchBendNotesResult(
            sourceTracks,
            createdTracks,
            replacedTracks,
            generatedNotes,
            skippedTracks);
        if (createdTracks == 0 && replacedTracks == 0)
            return EditorCommandResult<MidiForgeGeneratePitchBendNotesResult>.UnchangedResult(result);

        MidiForgeNotePrimitives.RefreshTrackIndexes(file);
        return EditorCommandResult<MidiForgeGeneratePitchBendNotesResult>.ChangedResult(
            result,
            refreshHints: new EditorRefreshHints(
                ReloadTrackList: true,
                ReloadSelectedTrack: options.DeleteOriginalTracks,
                ReloadEventList: options.DeleteOriginalTracks,
                ClearTrackSelection: true,
                ClearEventSelection: options.DeleteOriginalTracks,
                RebuildPreview: true));
    }

    private static List<MidiNote> GeneratePitchBendNotesForNote(
        MidiNote note,
        IReadOnlyList<PitchBendStep> steps)
    {
        var generatedNotes = new List<MidiNote>();
        var segmentStartTick = note.Time;
        // the bend already active when the note starts
        var semitones = steps.LastOrDefault(step => step.Time <= note.Time).Semitones;

        foreach (var step in steps.Where(step => step.Time > note.Time && step.Time < note.EndTime))
        {
            if (step.Semitones == semitones)
                continue;

            AddPitchBendGeneratedNote(generatedNotes, note, semitones, segmentStartTick, step.Time);
            segmentStartTick = step.Time;
            semitones = step.Semitones;
        }

        AddPitchBendGeneratedNote(generatedNotes, note, semitones, segmentStartTick, note.EndTime);
        return generatedNotes;
    }

    private static void AddPitchBendGeneratedNote(
        ICollection<MidiNote> notes,
        MidiNote sourceNote,
        int semitones,
        long startTick,
        long endTick)
    {
        var length = endTick - startTick;
        if (length <= 0) return;

        var note = MidiForgeNotePrimitives.CloneNoteWithNumber(
            sourceNote,
            Math.Clamp((byte)sourceNote.NoteNumber + semitones, 0, 127));
        note.Time = Math.Max(0, startTick);
        note.Length = length;
        notes.Add(note);
    }
}

public sealed record GeneratePitchBendNotesCommandOptions(
    IReadOnlyList<int> TrackIndices,
    MidiForgeGeneratePitchBendNotesOptions Options);
