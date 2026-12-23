using System;
using System.Collections.Generic;

using ZuneCommon.Game;

namespace MidiBard.PartySync;

/// <summary>
/// The party chat commands of play on multiple devices: "mb &lt;command&gt; [args]". The prefix keeps normal
/// conversation ("close one!") from running a command.
/// </summary>
internal static class PartyChatProtocol
{
    public const string Prefix = "mb";

    public const string PlayOnMultipleDevices = "pmd";
    public const string Load = "load";
    public const string UpdateInstrument = "updateinstrument";
    public const string Play = "play";
    public const string Stop = "stop";
    public const string Close = "close";
    public const string Ensemble = "ensemble";
    public const string Speed = "speed";
    public const string Transpose = "transpose";
    public const string Playlist = "playlist";
    public const string UpdateDefaultPerformer = "updatedefaultperformer";
    public const string DownloadSong = "downloadsong";
    public const string ArmSync = "armsync";

    /// <summary>
    /// Whether any party member may send the command: asking the leader's client to start the ensemble, and arming
    /// the heartbeat sync. Everything else is obeyed only when it comes from the party leader.
    /// </summary>
    public static bool IsOpenToMembers(string command, IReadOnlyList<string> args) =>
        Is(command, ArmSync) || (Is(command, Ensemble) && args.Count > 0 && Is(args[0], "start"));

    /// <summary>
    /// The party member who sent a message. The game links the name of every sender but the local player, whose own
    /// name may also be shortened by the chat settings: a message without a link that names no other member is ours.
    /// </summary>
    /// <param name="linkName">"Name@World" of the sender's player link, empty when there is none.</param>
    /// <param name="senderText">The sender as shown, "Name" or "Name@World".</param>
    public static PartyMember? ResolveSender(string linkName, string senderText, PartySnapshot party) =>
        linkName.Length > 0
            ? Find(linkName, party)
            : Find(senderText, party) ?? party.Local;

    private static PartyMember? Find(string fullName, PartySnapshot party)
    {
        var name = ChatSender.GetBaseName(fullName);
        var at = fullName.LastIndexOf('@');
        var world = at >= 0 ? fullName[(at + 1)..].Trim() : string.Empty;

        foreach (var member in party.Members)
        {
            if (string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase) &&
                (world.Length == 0 || member.HomeWorld.Length == 0 || Is(member.HomeWorld, world)))
            {
                return member;
            }
        }

        return null;
    }

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
