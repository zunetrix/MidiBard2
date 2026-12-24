using MidiBard.PartySync;

namespace MidiBard.Tests.PartySync;

public class PlaylistSongLocatorTests
{
    private static readonly string[] Playlist =
        [@"D:\midi\Africa.mid", @"D:\midi\Zelda.mid", @"D:\midi\Bohemian Rhapsody.mid", @"D:\other\Zelda.mid"];

    // the sender keeps its files elsewhere
    private static string Hash(string fileName) => PlaylistSongLocator.HashOf(@"C:\songs\" + fileName);

    [Theory]
    // same order
    [InlineData(1, "Africa.mid", 0)]
    // another order, or a number this playlist does not reach
    [InlineData(1, "Bohemian Rhapsody.mid", 2)]
    [InlineData(99, "bohemian rhapsody.MID", 2)]
    // two files with the same name: the number decides, else the first one
    [InlineData(4, "Zelda.mid", 3)]
    [InlineData(1, "Zelda.mid", 1)]
    [InlineData(1, "Missing.mid", -1)]
    public void Find_ByHash(int number, string fileName, int expected) =>
        PlaylistSongLocator.Find(Playlist, number, Hash(fileName)).ShouldBe(expected);

    [Theory]
    [InlineData(2, 1)]
    [InlineData(0, -1)]
    [InlineData(5, -1)]
    public void Find_WithoutAHash_UsesTheNumber(int number, int expected) =>
        PlaylistSongLocator.Find(Playlist, number, null).ShouldBe(expected);

    [Theory]
    // from the online library: no number, the file name decides
    [InlineData(0, "Zelda.mid", 0, "Zelda.mid", true)]
    [InlineData(0, "Africa.mid", 0, "Zelda.mid", false)]
    // downloaded here, in the sender's playlist
    [InlineData(0, "Zelda.mid", 7, "Zelda.mid", true)]
    [InlineData(0, null, 0, "Zelda.mid", false)]
    // no hash
    [InlineData(3, "Zelda.mid", 3, null, true)]
    [InlineData(3, "Zelda.mid", 4, null, false)]
    [InlineData(3, "Zelda.mid", 0, null, true)]
    public void Matches_TheLoadedSong(int loadedNumber, string? loadedFile, int number, string? fileName, bool expected) =>
        PlaylistSongLocator.Matches(loadedNumber, loadedFile, number, fileName == null ? null : Hash(fileName)).ShouldBe(expected);

    [Fact]
    public void Hash_IsStable()
    {
        // every device must compute the same one
        PlaylistSongLocator.HashOf("a").ShouldBe(PlaylistSongLocator.HashOf(@"C:\x\A"));
        PlaylistSongLocator.HashOf("Zelda.mid").Length.ShouldBe(PlaylistSongLocator.HashLength);
    }
}
