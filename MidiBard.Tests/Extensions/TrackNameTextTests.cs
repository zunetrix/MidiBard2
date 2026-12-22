using Melanchall.DryWetMidi.Core;

using MidiBard.Extensions.DryWetMidi;

namespace MidiBard.Tests.Extensions;

public class TrackNameTextTests
{
    [Theory]
    [InlineData("cello+1\0", "cello+1")]
    [InlineData("doublebass+2\0\0", "doublebass+2")]
    [InlineData("フルート\0", "フルート")]
    [InlineData("Flute ♪", "Flute ♪")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void StripNullChars_RemovesOnlyNul(string? input, string expected)
        => input.StripNullChars().ShouldBe(expected);

    [Fact]
    public void GetSequenceTrackName_StripsNulTerminator()
    {
        var chunk = new TrackChunk(new SequenceTrackNameEvent("clarinet\0"));
        chunk.GetSequenceTrackName().ShouldBe("clarinet");
    }

    [Fact]
    public void GetSequenceTrackName_EmptyWithoutNameEvent()
        => new TrackChunk().GetSequenceTrackName().ShouldBe(string.Empty);
}
