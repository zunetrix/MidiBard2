using System.Linq;

using MidiBard.RemoteControl;

using Shouldly;

using Xunit;

namespace MidiBard.Tests.RemoteControl;

public class GuestNameGeneratorTests
{
    private const string RequesterA = "requester-aaaaaaaaaaaa";
    private const string RequesterB = "requester-bbbbbbbbbbbb";

    [Fact]
    public void Generate_IsStableForTheSameRequester()
    {
        GuestNameGenerator.Generate(RequesterA).ShouldBe(GuestNameGenerator.Generate(RequesterA));
    }

    [Fact]
    public void Generate_EndsWithTheFullTag()
    {
        var name = GuestNameGenerator.Generate(RequesterA);

        name.ShouldEndWith(" #" + GuestNameGenerator.Tag(RequesterA));
        GuestNameGenerator.Tag(RequesterA).Length.ShouldBe(4);
        name.ShouldNotContain(RequesterA);
    }

    [Fact]
    public void Generate_UsesDefaultWords()
    {
        var name = GuestNameGenerator.Generate(RequesterA);

        GuestNameGenerator.DefaultAdjectives.ShouldContain(adjective => name.StartsWith(adjective + " "));
        GuestNameGenerator.DefaultNouns.ShouldContain(noun => name.Contains(" " + noun + " #"));
    }

    [Fact]
    public void Generate_UsesCustomLists()
    {
        GuestNameGenerator.Generate(RequesterA, ["Jolly"], ["Moogle"])
            .ShouldBe("Jolly Moogle #" + GuestNameGenerator.Tag(RequesterA));
    }

    [Fact]
    public void Generate_EmptyListsFallBackToDefaults()
    {
        GuestNameGenerator.Generate(RequesterA, [], null).ShouldBe(GuestNameGenerator.Generate(RequesterA));
    }

    [Fact]
    public void Generate_DifferentRequestersWithTheSameWordsKeepDifferentTags()
    {
        var a = GuestNameGenerator.Generate(RequesterA, ["Jolly"], ["Moogle"]);
        var b = GuestNameGenerator.Generate(RequesterB, ["Jolly"], ["Moogle"]);

        a.ShouldNotBe(b);
    }

    [Fact]
    public void DefaultLists_HaveNoDuplicatesAndFitTheWordLength()
    {
        foreach (var list in new[] { GuestNameGenerator.DefaultAdjectives, GuestNameGenerator.DefaultNouns })
        {
            list.Distinct().Count().ShouldBe(list.Count);
            list.ShouldAllBe(word => word.Length <= GuestNameGenerator.MaxWordLength);
            GuestNameGenerator.CleanWords(list).ShouldBe(list);
        }
    }

    [Fact]
    public void ParseWords_TrimsDropsBlanksAndDuplicates()
    {
        GuestNameGenerator.ParseWords("  Jolly \r\n\r\njolly\nGrumpy  Old\n<b>Bold</b>")
            .ShouldBe(["Jolly", "Grumpy Old", "bBold/b"]);
    }

    [Fact]
    public void ParseWords_ClipsLongWords()
    {
        GuestNameGenerator.ParseWords(new string('x', 40))!.Single().Length.ShouldBe(GuestNameGenerator.MaxWordLength);
    }

    [Fact]
    public void ParseWords_NothingLeftIsNull()
    {
        GuestNameGenerator.ParseWords(" \n \n").ShouldBeNull();
        GuestNameGenerator.ParseWords(null).ShouldBeNull();
    }

    [Fact]
    public void ResolveRequesterName_FallsBackToTheGeneratedName()
    {
        SongRequestQueue.ResolveRequesterName("  ", RequesterA).ShouldBe(GuestNameGenerator.Generate(RequesterA));
    }

    [Fact]
    public void ResolveRequesterName_UsesTheOptionsLists()
    {
        var options = new SongRequestOptions { GuestNameAdjectives = ["Jolly"], GuestNameNouns = ["Moogle"] };

        SongRequestQueue.ResolveRequesterName(null, RequesterA, options)
            .ShouldBe("Jolly Moogle #" + GuestNameGenerator.Tag(RequesterA));
    }

    [Fact]
    public void ResolveRequesterName_NicknameCannotCopyATag()
    {
        var other = GuestNameGenerator.Generate(RequesterB);

        var name = SongRequestQueue.ResolveRequesterName(other, RequesterA);

        name.ShouldNotEndWith("#" + GuestNameGenerator.Tag(RequesterB));
        SongRequestQueue.ResolveRequesterName("Tom #1", RequesterA).ShouldBe("Tom #1");
    }

    [Fact]
    public void ResolveRequesterName_OnlyATagFallsBackToTheGeneratedName()
    {
        SongRequestQueue.ResolveRequesterName("#BEEF", RequesterA).ShouldBe(GuestNameGenerator.Generate(RequesterA));
    }

    [Fact]
    public void Normalized_CleansTheLists()
    {
        var options = new SongRequestOptions
        {
            GuestNameAdjectives = ["  Jolly ", "jolly", ""],
            GuestNameNouns = [" "],
        }.Normalized();

        options.GuestNameAdjectives.ShouldBe(["Jolly"]);
        options.GuestNameNouns.ShouldBeNull();
    }
}
