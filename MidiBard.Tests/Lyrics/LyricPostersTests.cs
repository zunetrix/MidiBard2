using System;
using System.Collections.Generic;
using System.Linq;

using MidiBard.Util.Lyrics;

using ZuneCommon.Game.Party;

namespace MidiBard.Tests.Lyrics;

public class LyricPostersTests
{
    private const ulong AliceCid = 1, AliceAltCid = 2, AliceAlt2Cid = 3, BobCid = 4;

    private static readonly List<EnsembleMemberConfig> Members =
    [
        new()
        {
            Cid = AliceCid,
            Name = "Alice Smith",
            LinkedEnsembleMembers =
            [
                new EnsembleMember { Cid = AliceAltCid, Name = "Alt One" },
                new EnsembleMember { Cid = AliceAlt2Cid, Name = "Alt Two" },
            ],
        },
    ];

    private static readonly Dictionary<ulong, string> Names = new()
    {
        [AliceCid] = "Alice Smith", [AliceAltCid] = "Alt One", [AliceAlt2Cid] = "Alt Two", [BobCid] = "Bob Jones",
    };

    private static bool Posts(string performer, string me, ulong myCid, params ulong[] party)
        => PostsLine([performer], me, myCid, party);

    private static bool PostsLine(string[] performers, string me, ulong myCid, params ulong[] party)
        => LyricLine.ShouldPost(performers, me, myCid, Members, Party(party));

    private static PartyMember[] Party(params ulong[] cids)
        => cids.Select(cid => new PartyMember(cid, Names[cid], 0, "", 0, 0, false)).ToArray();

    [Fact]
    public void OtherPerformerOfTheLineInParty_LinkedMemberStaysSilent()
    {
        // "Alice,Bob:..." with Alice absent: Bob posts, Alice's linked member does not post it a second time
        PostsLine(["Alice", "Bob"], "Bob Jones", BobCid, AliceAltCid, BobCid).ShouldBeTrue();
        PostsLine(["Alice", "Bob"], "Alt One", AliceAltCid, AliceAltCid, BobCid).ShouldBeFalse();
    }

    [Fact]
    public void OtherConfiguredPerformerOfTheLineInParty_LinkedMemberStaysSilent()
    {
        var members = new List<EnsembleMemberConfig>(Members) { new() { Cid = BobCid, Name = "Bob Jones" } };
        var party = Party(AliceAltCid, BobCid);

        LyricLine.ShouldPost(["Alice", "Bob"], "Bob Jones", BobCid, members, party).ShouldBeTrue();
        LyricLine.ShouldPost(["Alice", "Bob"], "Alt One", AliceAltCid, members, party).ShouldBeFalse();
    }

    [Fact]
    public void AllPerformersOfTheLineInParty_AllPost()
    {
        PostsLine(["Alice", "Bob"], "Alice Smith", AliceCid, AliceCid, BobCid).ShouldBeTrue();
        PostsLine(["Alice", "Bob"], "Bob Jones", BobCid, AliceCid, BobCid).ShouldBeTrue();
        PostsLine(["Alice", "Bob"], "Alt One", AliceAltCid, AliceCid, AliceAltCid, BobCid).ShouldBeFalse();
    }

    [Fact]
    public void NobodyOfTheLineInParty_OnlyOneLinkedMemberPosts()
    {
        PostsLine(["Alice", "Bob"], "Alt One", AliceAltCid, AliceAltCid, AliceAlt2Cid).ShouldBeTrue();
        PostsLine(["Alice", "Bob"], "Alt Two", AliceAlt2Cid, AliceAltCid, AliceAlt2Cid).ShouldBeFalse();
    }

    [Fact]
    public void MainMemberInParty_PostsItself_LinkedDoNot()
    {
        Posts("Alice", "Alice Smith", AliceCid, AliceCid, AliceAltCid).ShouldBeTrue();
        Posts("Alice", "Alt One", AliceAltCid, AliceCid, AliceAltCid).ShouldBeFalse();
    }

    [Fact]
    public void MainMemberAbsent_FirstLinkedInPartyPosts()
    {
        Posts("Alice", "Alt One", AliceAltCid, AliceAltCid, AliceAlt2Cid, BobCid).ShouldBeTrue();
        Posts("Alice", "Alt Two", AliceAlt2Cid, AliceAltCid, AliceAlt2Cid, BobCid).ShouldBeFalse();
        Posts("Alice", "Alt Two", AliceAlt2Cid, AliceAlt2Cid, BobCid).ShouldBeTrue();
    }

    [Fact]
    public void NobodyOfTheGroupInParty_FallsBackToTheName()
    {
        Posts("Alice", "Bob Jones", BobCid, BobCid).ShouldBeFalse();
    }

    [Fact]
    public void NotInParty_TheNamedCharacterPosts()
    {
        Posts("Alice", "Alice Smith", AliceCid).ShouldBeTrue();
        Posts("Alice", "Alt One", AliceAltCid).ShouldBeFalse();
    }

    [Fact]
    public void NotAConfiguredMember_MatchesTheName()
    {
        Posts("Bob", "Bob Jones", BobCid, BobCid, AliceCid).ShouldBeTrue();
        Posts("Bob", "Alice Smith", AliceCid, BobCid, AliceCid).ShouldBeFalse();
    }
}
