using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using MidiBard.Managers;

using ZuneCommon.Game;

namespace MidiBard.PartySync;

/// <summary>A track given to a performer. <paramref name="Track"/> is 0-based (1-based in the message).</summary>
internal readonly record struct TrackPart(string Performer, int Track, uint Instrument, int Transpose);

/// <summary>One "tracks" message; a setup too long for one chat line comes in <paramref name="PageCount"/> of them.</summary>
/// <param name="SongNumber">1-based number of the song in the playlist, 0 when the song is not from the playlist.</param>
internal sealed record TrackSetupMessage(int SongNumber, int Page, int PageCount, IReadOnlyList<TrackPart> Parts);

/// <summary>
/// The track setup of a song as party chat text: "tracks 12 k2f0:1i5,2i5t+12 x9a1:3i11" is song 12, tracks 1 and 2
/// (instrument 5, track 2 transposed +12) for performer k2f0, and track 3 (instrument 11) for x9a1. Tracks left out
/// are disabled. A long setup is split in pages: "tracks 12 p1/2 ...".
/// </summary>
internal static partial class TrackSetup
{
    public const string Command = "tracks";

    // the chat box takes 500 bytes, "/p mb " included
    public const int MaxCommandLength = 480;

    [GeneratedRegex(@"^(\d{1,3})i(\d{1,3})(?:t([+-]\d{1,3}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex PartRegex();

    [GeneratedRegex(@"^p(\d{1,2})/(\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex PageRegex();

    /// <summary>
    /// A short code for a character, the same on every client: party members are listed in a different order on each
    /// one, and content ids stay out of chat.
    /// </summary>
    public static string PerformerCode(string name, uint homeWorldId)
    {
        // FNV-1a: string.GetHashCode changes with every process
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes($"{name}@{homeWorldId}"))
            hash = unchecked((hash ^ b) * 16777619u);

        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        Span<char> code = stackalloc char[4];
        for (var i = 0; i < code.Length; i++)
        {
            code[i] = digits[(int)(hash % 36)];
            hash /= 36;
        }

        return new string(code);
    }

    public static string PerformerCode(PartyMember member) => PerformerCode(member.Name, member.HomeWorldId);

    /// <summary>The enabled tracks of <paramref name="config"/> and who of <paramref name="party"/> plays each one.</summary>
    /// <param name="performerOf">The content id of the party member who plays the track, 0 for nobody.</param>
    public static List<TrackPart> GetParts(MidiFileConfig config, PartySnapshot party, Func<DbTrack, ulong> performerOf)
    {
        var parts = new List<TrackPart>();
        for (var i = 0; i < config.Tracks.Count; i++)
        {
            var track = config.Tracks[i];
            if (track.Enabled && party.TryGet(performerOf(track), out var member))
                parts.Add(new TrackPart(PerformerCode(member), i, track.Instrument, track.Transpose));
        }

        return parts;
    }

    /// <summary>
    /// Changes <paramref name="config"/> to the received setup: only the tracks in <paramref name="parts"/> stay enabled.
    /// False, with nothing changed, when it names a track the song does not have (another midi file).
    /// </summary>
    public static bool TryApply(MidiFileConfig config, IReadOnlyList<TrackPart> parts, PartySnapshot party)
    {
        if (parts.Any(p => p.Track >= config.Tracks.Count))
            return false;

        foreach (var track in config.Tracks)
            track.Enabled = false;

        foreach (var part in parts)
        {
            var performer = party.Members.FirstOrDefault(m => PerformerCode(m) == part.Performer);
            if (performer.ContentId == 0)
                continue;

            var track = config.Tracks[part.Track];
            track.Enabled = true;
            track.Instrument = part.Instrument;
            track.Transpose = part.Transpose;
            track.AssignedCids = [performer.ContentId];
        }

        return true;
    }

    /// <summary>The chat commands (without the "mb" prefix) that send the setup.</summary>
    public static List<string> Format(int songNumber, IEnumerable<TrackPart> parts, int maxLength = MaxCommandLength)
    {
        // room for the page token of a split setup
        var headLength = $"{Command} {songNumber} p99/99".Length;
        var pages = new List<StringBuilder> { new() };
        foreach (var performer in parts.GroupBy(p => p.Performer))
        {
            var open = false;
            foreach (var part in performer)
            {
                var text = string.Create(CultureInfo.InvariantCulture, $"{part.Track + 1}i{part.Instrument}");
                if (part.Transpose != 0)
                    text += "t" + part.Transpose.ToString("+0;-0", CultureInfo.InvariantCulture);

                var next = open ? $",{text}" : $" {performer.Key}:{text}";
                if (headLength + pages[^1].Length + next.Length > maxLength)
                {
                    pages.Add(new StringBuilder());
                    next = $" {performer.Key}:{text}";
                }

                pages[^1].Append(next);
                open = true;
            }
        }

        return pages
            .Select((page, i) => pages.Count == 1
                ? $"{Command} {songNumber}{page}"
                : $"{Command} {songNumber} p{i + 1}/{pages.Count}{page}")
            .ToList();
    }

    /// <summary>Reads what follows "tracks"; null when it is not a valid setup.</summary>
    public static TrackSetupMessage? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var songNumber))
            return null;

        int page = 1, pageCount = 1, next = 1;
        if (args.Count > 1 && PageRegex().Match(args[1]) is { Success: true } pageMatch)
        {
            page = int.Parse(pageMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            pageCount = int.Parse(pageMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            if (page < 1 || page > pageCount)
                return null;
            next = 2;
        }

        var parts = new List<TrackPart>();
        foreach (var arg in args.Skip(next))
        {
            var colon = arg.IndexOf(':');
            if (colon <= 0)
                return null;

            foreach (var text in arg[(colon + 1)..].Split(','))
            {
                var match = PartRegex().Match(text);
                if (!match.Success)
                    return null;

                var track = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
                if (track < 0)
                    return null;

                parts.Add(new TrackPart(
                    arg[..colon],
                    track,
                    uint.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                    match.Groups[3].Success
                        ? int.Parse(match.Groups[3].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
                        : 0));
            }
        }

        return new TrackSetupMessage(songNumber, page, pageCount, parts);
    }
}

/// <summary>Puts the pages of a split setup together. A first page starts over.</summary>
internal sealed class TrackSetupAssembler
{
    private readonly List<TrackSetupMessage> _pages = [];

    /// <summary>The whole setup once its last page is in; null while pages are missing.</summary>
    public TrackSetupMessage? Add(TrackSetupMessage message)
    {
        if (message.Page == 1)
            _pages.Clear();

        // chat keeps the order: anything else is the rest of a setup whose start was missed
        if (message.Page != _pages.Count + 1 ||
            (_pages.Count > 0 && (_pages[0].SongNumber != message.SongNumber || _pages[0].PageCount != message.PageCount)))
        {
            _pages.Clear();
            return null;
        }

        _pages.Add(message);
        if (_pages.Count < message.PageCount)
            return null;

        var whole = new TrackSetupMessage(message.SongNumber, 1, 1, _pages.SelectMany(p => p.Parts).ToList());
        _pages.Clear();
        return whole;
    }
}
