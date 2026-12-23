using MidiBard.PartySync;

using ZuneCommon.Game.Party;

namespace MidiBard.Tests.PartySync;

public class PartyChatProtocolTests
{
    private static readonly PartySnapshot Party = new(
        [
            new PartyMember(1, "Me Myself", 10, "Odin", 23, 90, false),
            new PartyMember(2, "Lead Bard", 10, "Odin", 23, 90, true),
            new PartyMember(3, "Lead Bard", 11, "Shiva", 23, 90, false),
        ],
        localContentId: 1, leaderContentId: 2, partyId: 1, isCrossWorld: false);

    [Theory]
    [InlineData("Lead Bard@Odin", "", 2ul)]
    [InlineData("Lead Bard@Shiva", "", 3ul)]
    [InlineData("", "Lead Bard@Shiva", 3ul)]
    // the local player has no link, and the chat settings may shorten the name
    [InlineData("", "Me Myself", 1ul)]
    [InlineData("", "M. Myself", 1ul)]
    public void ResolveSender_FindsTheMember(string link, string text, ulong expected) =>
        PartyChatProtocol.ResolveSender(link, text, Party)!.Value.ContentId.ShouldBe(expected);

    [Fact]
    public void ResolveSender_LinkedStrangerIsNobody() =>
        PartyChatProtocol.ResolveSender("Some One@Odin", "Some One", Party).ShouldBeNull();

    [Theory]
    [InlineData("ensemble", "start", true)]
    [InlineData("ensemble", "stop", false)]
    [InlineData("armsync", "x", true)]
    [InlineData("close", "x", false)]
    [InlineData("load", "2", true)]
    [InlineData("tracks", "2", false)]
    public void OnlyLoadEnsembleStartAndArmSyncAreOpenToMembers(string command, string arg, bool open) =>
        PartyChatProtocol.IsOpenToMembers(command, [arg]).ShouldBe(open);

    [Fact]
    public void SentMessages_TakesEachEchoOnce_UntilItExpires()
    {
        var sent = new SentMessages();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        sent.Add("mb load 5", now);
        sent.Add("mb load 6", now);

        sent.TryTakeEcho("mb load 6", now.AddSeconds(1)).ShouldBeTrue();
        // typed by hand afterwards: runs
        sent.TryTakeEcho("mb load 6", now.AddSeconds(2)).ShouldBeFalse();
        sent.TryTakeEcho("mb load 5", now.AddSeconds(30)).ShouldBeFalse();
    }
}
