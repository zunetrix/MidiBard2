using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control;
using MidiBard.Control.MidiControl.Editing;
using MidiBard.Control.MidiControl.Editing.Commands;
using MidiBard.Control.MidiControl.Editing.Commands.Track;
using MidiBard.Control.MidiControl.Editing.State;

namespace MidiBard.Tests.Control.MidiControl.Editing.Commands;

// the track name aliases are static: see TrackNameAliasScope
[Collection(nameof(TrackNameParserAliasTests))]
public class StandardizeTrackNamesCommandTests
{
    [Theory]
    [InlineData("bass Drum +2", "BassDrum +2")]
    [InlineData("piano +1 (1)", "Piano +1 (1)")]
    [InlineData("piano +1 (a)", "Piano +1 (a)")]
    [InlineData("piano +1 (b)", "Piano +1 (b)")]
    [InlineData("Bass Drums", "BassDrum")]
    [InlineData("SnareDrums-1", "SnareDrum-1")]
    [InlineData("Clean Lead +1", "ElectricGuitarClean Lead +1")]
    [InlineData("Lead Sax", "Lead Saxophone")]
    public void StandardNameReplacesOnlyTheInstrumentName(string trackName, string expected)
    {
        using var aliases = new TrackNameAliasScope();

        StandardizeTrackNamesCommand.TryGetStandardName(DefaultEditorMidiMapProvider.Instance, trackName, out var name)
            .ShouldBeTrue();
        name.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Piano +1 (a)")]
    [InlineData("BassDrum")]
    [InlineData("Lead Melody")]
    [InlineData("")]
    [InlineData("ProgramElectricGuitar")]
    public void NoStandardNameForStandardOrUnknownNames(string trackName)
    {
        using var aliases = new TrackNameAliasScope();

        StandardizeTrackNamesCommand.TryGetStandardName(DefaultEditorMidiMapProvider.Instance, trackName, out _)
            .ShouldBeFalse();
    }

    [Fact]
    public void ParserGivesWhereTheInstrumentNameIs()
    {
        using var aliases = new TrackNameAliasScope();

        TrackNameParser.TryFindInstrumentName("Lead bass Drum +2", out var instrumentId, out var index, out var length)
            .ShouldBeTrue();
        instrumentId.ShouldBe(PerformInstruments.BassDrum);
        "Lead bass Drum +2".Substring(index, length).ShouldBe("bass Drum");

        TrackNameParser.TryFindInstrumentName("Lead Melody", out _, out _, out _).ShouldBeFalse();
    }

    [Fact]
    public void Execute_RenamesSelectedTracksAndUndoes()
    {
        using var aliases = new TrackNameAliasScope();
        var file = CreateEditableFile(
            CreateTrack("bass Drum +2", 36),
            CreateTrack("piano +1 (a)", 60),
            CreateTrack("Lead Melody", 64),
            CreateTrack("Clean", 67));
        var session = new MidiEditorSessionState { File = file };

        var result = new EditorCommandExecutor().Execute(
            new StandardizeTrackNamesCommand(),
            EditorCommandContext.Create(session),
            new StandardizeTrackNamesOptions([0, 1, 2]));

        result.Succeeded.ShouldBeTrue();
        result.Changed.ShouldBeTrue();
        result.Result!.Value.SourceTracks.ShouldBe(3);
        result.Result.Value.RenamedTracks.ShouldBe(2);
        file.Tracks.Select(track => track.Name).ShouldBe(["BassDrum +2", "Piano +1 (a)", "Lead Melody", "Clean"]);

        session.History.Undo(file).ShouldBeTrue();
        file.Tracks.Select(track => track.Name).ShouldBe(["bass Drum +2", "piano +1 (a)", "Lead Melody", "Clean"]);
    }

    [Fact]
    public void Execute_NothingToRenameIsUnchanged()
    {
        using var aliases = new TrackNameAliasScope();
        var file = CreateEditableFile(CreateTrack("Piano", 60), CreateTrack("Lead Melody", 64));
        var session = new MidiEditorSessionState { File = file };

        var result = new EditorCommandExecutor().Execute(
            new StandardizeTrackNamesCommand(),
            EditorCommandContext.Create(session),
            new StandardizeTrackNamesOptions([0, 1]));

        result.Succeeded.ShouldBeTrue();
        result.Changed.ShouldBeFalse();
        file.IsDirty.ShouldBeFalse();
    }

    private static EditableMidiFile CreateEditableFile(params TrackChunk[] chunks)
        => new(new MidiFile(chunks)
        {
            TimeDivision = new TicksPerQuarterNoteTimeDivision(480),
        });

    private static TrackChunk CreateTrack(string name, int noteNumber)
    {
        var chunk = new TrackChunk();
        chunk.Events.Add(new SequenceTrackNameEvent(name));
        using var manager = chunk.ManageNotes();
        manager.Objects.Add(new Note((SevenBitNumber)(byte)noteNumber, 120, 0) { Velocity = (SevenBitNumber)100 });
        return chunk;
    }
}
