using MidiBard.Control;

namespace MidiBard.Tests.Control;

public class TrackNameParserTests
{
    [Theory]
    [InlineData("Piano", PerformInstruments.Piano)]
    [InlineData("piano", PerformInstruments.Piano)]
    [InlineData("PIANO", PerformInstruments.Piano)]
    [InlineData("Piano+1", PerformInstruments.Piano)]
    [InlineData("Piano RH", PerformInstruments.Piano)]
    [InlineData("PianoLeft", PerformInstruments.Piano)]
    [InlineData("Flute", PerformInstruments.Flute)]
    [InlineData("Lute (Flute double)", PerformInstruments.Lute)]
    [InlineData("French Horn", PerformInstruments.Horn)]
    [InlineData("Bass Drum", PerformInstruments.BassDrum)]
    [InlineData("BassDrum", PerformInstruments.BassDrum)]
    [InlineData("BASSDRUM", PerformInstruments.BassDrum)]
    [InlineData("Snare", PerformInstruments.SnareDrum)]
    [InlineData("Snare Drum", PerformInstruments.SnareDrum)]
    [InlineData("Sax", PerformInstruments.Saxophone)]
    [InlineData("Double Bass", PerformInstruments.DoubleBass)]
    [InlineData("Contrabass", PerformInstruments.DoubleBass)]
    [InlineData("Viola", PerformInstruments.Viola)]
    [InlineData("Violin 1-2", PerformInstruments.Violin)]
    [InlineData("Electric Guitar", GuitarInstruments.Overdriven)]
    [InlineData("ElectricGuitarClean", GuitarInstruments.Clean)]
    [InlineData("Electric Guitar: Power Chords", GuitarInstruments.PowerChords)]
    [InlineData("ElectricGuitarSpecial+1", GuitarInstruments.Special)]
    [InlineData("electric guitar power chords +2 (a)", GuitarInstruments.PowerChords)]
    [InlineData("electricguitarpowerchords +1 a", GuitarInstruments.PowerChords)]
    [InlineData("electricguitarpowerchords +1 (1)", GuitarInstruments.PowerChords)]
    [InlineData("electricguitarpowerchords +1 (2)", GuitarInstruments.PowerChords)]
    [InlineData("Lead Melody Piano Part A", PerformInstruments.Piano)]
    [InlineData("bassdrum-1", PerformInstruments.BassDrum)]
    [InlineData("BassDrum+2", PerformInstruments.BassDrum)]
    [InlineData("snare-1", PerformInstruments.SnareDrum)]
    [InlineData("Program:ElectricGuitar", GuitarInstruments.Overdriven)]
    [InlineData("ProgramElectricGuitar", GuitarInstruments.Overdriven)]
    [InlineData("Program", GuitarInstruments.Overdriven)]
    [InlineData("Bass Drums +2", PerformInstruments.BassDrum)]
    [InlineData("BassDrums", PerformInstruments.BassDrum)]
    [InlineData("Snare Drums +2", PerformInstruments.SnareDrum)]
    [InlineData("Cymbals", PerformInstruments.Cymbal)]
    [InlineData("Crash Cymbals -1", PerformInstruments.Cymbal)]
    [InlineData("Bongos", PerformInstruments.Bongo)]
    public void InstrumentFromTrackName(string trackName, uint instrumentId)
    {
        TrackNameParser.GetInstrumentId(trackName).ShouldBe(instrumentId);
    }

    [Theory]
    [InlineData("Sharp Lead")]
    [InlineData("Harpsichord")]
    [InlineData("Shorn")]
    [InlineData("Saxon chant")]
    [InlineData("Guitar")]
    [InlineData("Untitled")]
    [InlineData("")]
    public void NoInstrumentInsideOtherWords(string trackName)
    {
        TrackNameParser.GetInstrumentId(trackName).ShouldBeNull();
    }

    [Fact]
    public void DefaultInstrumentWhenTheNameHasNone()
    {
        TrackNameParser.GetInstrumentId("Melody", defaultInstrumentId: 5).ShouldBe(5u);
        TrackNameParser.GetInstrumentId("Harp", defaultInstrumentId: 5).ShouldBe(PerformInstruments.Harp);
    }

    [Fact]
    public void FixedAndDefaultNamesOfAnInstrument()
    {
        TrackNameParser.GetCanonicalName(PerformInstruments.SnareDrum).ShouldBe("SnareDrum");
        TrackNameParser.CreateDefaultAliases()[PerformInstruments.SnareDrum].ShouldBe(["SnareDrums", "Snare"]);
    }

    [Theory]
    [InlineData("Piano+1", 12)]
    [InlineData("Piano -1", -12)]
    [InlineData("Piano + 2", 24)]
    [InlineData("Harp (+1)", 12)]
    [InlineData("Harp -1 (+2)", 24)]
    [InlineData("electric guitar power chords +2 (a)", 24)]
    [InlineData("electricguitarpowerchords +1 a", 12)]
    [InlineData("electricguitarpowerchords +1 (1)", 12)]
    [InlineData("electricguitarpowerchords +1 (2)", 12)]
    [InlineData("bassdrum-1", -12)]
    [InlineData("BassDrum+2", 24)]
    [InlineData("snare-1", -12)]
    [InlineData("Piano +12", 0)]
    [InlineData("ElectricGuitarClean (Transposed -12)", 0)]
    [InlineData("ElectricGuitarClean (Transposed -24)", 0)]
    [InlineData("Violin 1-2", 0)]
    [InlineData("Lute-2nd", 0)]
    [InlineData("Piano", 0)]
    public void TransposeFromTrackName(string trackName, int semitones)
    {
        TrackNameParser.GetTranspose(trackName).ShouldBe(semitones);
    }

    [Theory]
    [InlineData("Piano+1", "Piano")]
    [InlineData("Piano -1", "Piano")]
    [InlineData("Harp (+1)", "Harp")]
    [InlineData("Lute (Transposed +12)", "Lute")]
    [InlineData("electric guitar power chords +2 (a)", "electric guitar power chords (a)")]
    [InlineData("electricguitarpowerchords +1 (2)", "electricguitarpowerchords (2)")]
    [InlineData("bassdrum-1", "bassdrum")]
    [InlineData("Piano +12", "Piano +12")]
    [InlineData("Violin 1-2", "Violin 1-2")]
    public void RemoveTransposeKeepsWhatIsNotAModifier(string trackName, string cleaned)
    {
        TrackNameParser.RemoveTranspose(trackName).ShouldBe(cleaned);
    }

    [Theory]
    [InlineData("ProgramElectricGuitar", true)]
    [InlineData("Program: Electric Guitar", true)]
    [InlineData("Program", false)]
    [InlineData("Electric Guitar", false)]
    public void ProgramElectricGuitarTrackName(string trackName, bool expected)
    {
        TrackNameParser.IsProgramElectricGuitar(trackName).ShouldBe(expected);
    }
}
