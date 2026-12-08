using MidiBard.Playlist;

using Shouldly;

using Xunit;

namespace MidiBard.Tests.Extensions;

public class SongTemplateTests
{
    private static Song Song(string? artist = "Queen") => new() { Name = "Bohemian Rhapsody", Artist = artist };

    [Theory]
    [InlineData("{SongName} - {Artist}", "Queen", "Bohemian Rhapsody - Queen")]
    [InlineData("[[{Artist} - ]]{SongName}", "Queen", "Queen - Bohemian Rhapsody")]
    [InlineData("[[{Artist} - ]]{SongName}", null, "Bohemian Rhapsody")]
    [InlineData("[[{Artist} - ]]{SongName}", "  ", "Bohemian Rhapsody")]
    [InlineData("{SongName}[[ ({Year})]]", "Queen", "Bohemian Rhapsody")]
    [InlineData("{SongName}[[ - {Artist}]][[ #{Tag[0]}]]", "Queen", "Bohemian Rhapsody - Queen")]
    [InlineData("{SongName}[[ no tokens]]", "Queen", "Bohemian Rhapsody no tokens")]
    [InlineData("{Unknown} {SongName}", "Queen", "{Unknown} Bohemian Rhapsody")]
    public void FormatFromTemplate_OptionalParts(string template, string? artist, string expected)
    {
        Song(artist).FormatFromTemplate(template).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Aaa", "♪ Bohemian Rhapsody ♪ requested by Aaa")]
    [InlineData(null, "♪ Bohemian Rhapsody ♪")]
    public void FormatFromTemplate_Requester(string? requester, string expected)
    {
        Song().FormatFromTemplate("♪ {SongName} ♪[[ requested by {Requester}]]", requester).ShouldBe(expected);
    }

    [Fact]
    public void FormatFromTemplate_ValuesAreNotExpandedAgain()
    {
        Song().FormatFromTemplate("{SongName}[[ by {Requester}]]", "{Artist}").ShouldBe("Bohemian Rhapsody by {Artist}");
        Song("{SongName}").FormatFromTemplate("{Artist} - {SongName}").ShouldBe("{SongName} - Bohemian Rhapsody");
    }
}
