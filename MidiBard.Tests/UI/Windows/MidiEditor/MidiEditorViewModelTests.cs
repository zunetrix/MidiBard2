namespace MidiBard.Tests.UI.Windows.MidiEditor;

public class MidiEditorTrackNamingTests
{
    [Theory]
    [InlineData("Harp", 1, "Harp +1")]
    [InlineData("Harp+1", 0, "Harp")]
    [InlineData("Snare Drum+2", -1, "Snare Drum -1")]
    [InlineData("Lute (+1)", 2, "Lute +2")]
    [InlineData("Piano", 9, "Piano +4")]
    [InlineData("Violin +1", 2, "Violin +2")]
    [InlineData("Saxophone a", 1, "Saxophone +1 a")]
    [InlineData("Tuba +2 e", 3, "Tuba +3 e")]
    [InlineData("Tuba e +2", 1, "Tuba +1 e")]
    [InlineData("Tuba +1 e", 0, "Tuba e")]
    [InlineData("Bass Drum left", -1, "Bass Drum -1 left")]
    [InlineData("Violin2 b", 1, "Violin2 +1 b")]
    [InlineData("Solo Sax a", 1, "Solo Sax +1 a")]
    [InlineData("Melody a", 1, "Melody a +1")]
    public void WithOctave_ReplacesTheSuffix(string name, int octaves, string expected)
        => MidiEditorTrackNaming.WithOctave(name, octaves).ShouldBe(expected);

    [Theory]
    [InlineData("Harp+1", 1)]
    [InlineData("Lute -2", -2)]
    [InlineData("Violin 1-2", 0)]
    [InlineData("Piano", 0)]
    public void GetOctave_ReadsTheSuffix(string name, int expected)
        => MidiEditorTrackNaming.GetOctave(name).ShouldBe(expected);

    [Fact]
    public void WithPickedInstrument_KeepsTheCurrentOctave()
        => MidiEditorTrackNaming.WithPickedInstrument("Trumpet", "Harp-1").ShouldBe("Trumpet -1");

    [Fact]
    public void WithPickedInstrument_KeepsThePickedNameSuffix()
        => MidiEditorTrackNaming.WithPickedInstrument("BassDrum+2", "Harp-1").ShouldBe("BassDrum+2");
}

public class MidiEditorPitchViewTests
{
    [Fact]
    public void Fit_ShowsTheWholePlayableRangeWhenThereIsRoom()
    {
        var (noteHeight, top) = MidiEditorPitchView.Fit(390f, MidiEditorPitchView.PlayableLow, MidiEditorPitchView.PlayableHigh);

        noteHeight.ShouldBe(10f);
        var visible = 390f / noteHeight;
        var bottom = top - visible;
        bottom.ShouldBeLessThanOrEqualTo(48f);
        top.ShouldBeGreaterThanOrEqualTo(85f);
    }

    [Fact]
    public void Fit_UsesTheMinimumHeightAndCentersWhenTooShort()
    {
        var (noteHeight, top) = MidiEditorPitchView.Fit(90f, 48, 84, minNoteHeight: 9f);

        noteHeight.ShouldBe(9f);
        var visible = 90f / noteHeight;
        (top - visible * 0.5f).ShouldBe(66.5f, 0.01f);
    }

    [Fact]
    public void Fit_KeepsTheTopInsideTheMidiRange()
    {
        var (_, top) = MidiEditorPitchView.Fit(200f, 120, 127);
        top.ShouldBeLessThanOrEqualTo(128f);
    }
}

public class MidiEditorToolMappingTests
{
    [Theory]
    [InlineData(EditorMouseTool.Pointer, EditorHitZone.Body, EditorToolAction.Move)]
    [InlineData(EditorMouseTool.Pointer, EditorHitZone.EndEdge, EditorToolAction.ResizeEnd)]
    [InlineData(EditorMouseTool.Pointer, EditorHitZone.StartEdge, EditorToolAction.ResizeStart)]
    [InlineData(EditorMouseTool.Pointer, EditorHitZone.None, EditorToolAction.BoxSelect)]
    [InlineData(EditorMouseTool.Pencil, EditorHitZone.None, EditorToolAction.Draw)]
    [InlineData(EditorMouseTool.Pencil, EditorHitZone.Body, EditorToolAction.Move)]
    [InlineData(EditorMouseTool.Eraser, EditorHitZone.Body, EditorToolAction.Erase)]
    [InlineData(EditorMouseTool.Eraser, EditorHitZone.None, EditorToolAction.Erase)]
    [InlineData(EditorMouseTool.Hand, EditorHitZone.Body, EditorToolAction.Pan)]
    [InlineData(EditorMouseTool.ContextMenu, EditorHitZone.Body, EditorToolAction.ContextMenu)]
    public void Resolve_MapsToolAndHit(EditorMouseTool tool, EditorHitZone hit, EditorToolAction expected)
        => MidiEditorToolMapping.Resolve(tool, hit).ShouldBe(expected);

    [Fact]
    public void Resolve_AltTurnsThePointerIntoThePencil()
        => MidiEditorToolMapping.Resolve(EditorMouseTool.Pointer, EditorHitZone.None, altHeld: true)
            .ShouldBe(EditorToolAction.Draw);
}

public class MidiEditorLaneThumbnailTests
{
    [Fact]
    public void Build_EmptyTrackHasNoRuns()
        => MidiEditorLaneThumbnail.Build([], 100, 8, 10, 60, 72).ShouldBeEmpty();

    [Fact]
    public void Build_MergesTouchingNotesOnOneRowIntoOneRun()
    {
        var notes = new List<(double, double, int)>
        {
            (0.0, 1.0, 60),
            (1.0, 2.0, 60),
        };

        var runs = MidiEditorLaneThumbnail.Build(notes, 100, 8, 10, 60, 60);

        runs.ShouldHaveSingleItem();
        runs[0].ShouldBe(new LaneThumbnailRun(0, 20, 0));
    }

    [Fact]
    public void Build_PutsHigherNotesOnUpperRows()
    {
        var notes = new List<(double, double, int)>
        {
            (0.0, 1.0, 48),
            (5.0, 6.0, 84),
        };

        var runs = MidiEditorLaneThumbnail.Build(notes, 10, 4, 10, 48, 84);

        runs.Length.ShouldBe(2);
        var high = runs.Single(r => r.X0 == 5);
        var low = runs.Single(r => r.X0 == 0);
        high.Row.ShouldBeLessThan(low.Row);
    }

    [Fact]
    public void Build_ShortNotesTakeAtLeastOnePixel()
    {
        var notes = new List<(double, double, int)> { (0.0, 0.0001, 60) };

        var runs = MidiEditorLaneThumbnail.Build(notes, 100, 4, 100, 60, 60);

        runs.ShouldHaveSingleItem();
        (runs[0].X1 - runs[0].X0).ShouldBe(1);
    }

    [Fact]
    public void Build_SameNoteGetsTheSameRowWhateverTheTrackRange()
    {
        // the row comes from the song range, not the track's own: a lone G3 and a lone E4 keep their order
        var bass = MidiEditorLaneThumbnail.Build([(0.0, 1.0, 55)], 10, 24, 10, 28, 96);
        var snare = MidiEditorLaneThumbnail.Build([(0.0, 1.0, 64)], 10, 24, 10, 28, 96);

        snare[0].Row.ShouldBeLessThan(bass[0].Row);
    }
}

public class MidiEditorArrangeHeightTests
{
    [Fact]
    public void ClampArrangeHeight_UsesAShareOfTheWindowByDefault()
        => MidiEditorPanelLayout.ClampArrangeHeight(1000f, 0f, 1f).ShouldBe(350f);

    [Fact]
    public void ClampArrangeHeight_KeepsRoomForThePianoRoll()
        => MidiEditorPanelLayout.ClampArrangeHeight(600f, 900f, 1f).ShouldBe(600f - 160f - 5f);

    [Fact]
    public void ClampArrangeHeight_HasAMinimum()
        => MidiEditorPanelLayout.ClampArrangeHeight(600f, 10f, 1f).ShouldBe(70f);
}
