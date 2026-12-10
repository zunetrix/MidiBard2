using System;
using System.Collections.Generic;

namespace MidiBard.Control.MidiControl.Editing.Commands.Track;

/// <summary>
/// Replaces the instrument name in track names (a default name, an alias or a client-language name, see
/// TrackNameParser) with that instrument's name in the MIDI maps; the rest of the name stays as it is:
/// "bass Drum +2" becomes "BassDrum +2", "piano +1 (a)" becomes "Piano +1 (a)". Other tracks are left alone.
/// </summary>
[EditorOperation(
    OperationId,
    "Standardize Track Names",
    Scope = EditorOperationScope.Track,
    MenuPath = "Track/Names",
    RequiresSelectedTracks = true)]
public sealed class StandardizeTrackNamesCommand
    : EditorOperationBase, IEditorCommand<StandardizeTrackNamesOptions, MidiForgeTrackNameResult>
{
    public const string OperationId = "track.standardize-names";

    /// <summary>The standard name of <paramref name="trackName"/>; false when it picks no instrument or already is it.</summary>
    public static bool TryGetStandardName(IEditorMidiMapProvider mapProvider, string? trackName, out string standardName)
    {
        ArgumentNullException.ThrowIfNull(mapProvider);

        if (!mapProvider.TryStandardizeTrackName(trackName ?? string.Empty, out standardName))
            return false;

        return !string.Equals(trackName?.Trim(), standardName, StringComparison.Ordinal);
    }

    public EditorCommandValidation Validate(EditorCommandContext context, StandardizeTrackNamesOptions options)
    {
        if (options.TrackIndices is null)
            return EditorCommandValidation.Failure("Choose at least one track.");

        return EditorCommandValidation.Success;
    }

    public EditorCommandResult<MidiForgeTrackNameResult> Execute(
        EditorCommandContext context,
        StandardizeTrackNamesOptions options)
    {
        var validTrackIndices = MidiForgeTrackNamePrimitives.GetValidPerformanceTrackIndices(
            context.File,
            options.TrackIndices);
        var renamedTracks = 0;

        foreach (var trackIndex in validTrackIndices)
        {
            var track = context.File.Tracks[trackIndex];
            if (TryGetStandardName(context.Services.MidiMapProvider, track.Name, out var standardName)
                && MidiForgeTrackNamePrimitives.SetEditableTrackName(track, standardName))
            {
                renamedTracks++;
            }
        }

        var result = new MidiForgeTrackNameResult(validTrackIndices.Length, renamedTracks);
        if (renamedTracks == 0)
            return EditorCommandResult<MidiForgeTrackNameResult>.UnchangedResult(result);

        return EditorCommandResult<MidiForgeTrackNameResult>.ChangedResult(
            result,
            refreshHints: new EditorRefreshHints(
                ReloadTrackList: true,
                ReloadSelectedTrack: true,
                RebuildPreview: true));
    }
}

public sealed record StandardizeTrackNamesOptions(IReadOnlyList<int> TrackIndices);
