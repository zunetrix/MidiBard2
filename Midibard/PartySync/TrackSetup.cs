using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using MidiBard.Control;
using MidiBard.Managers;

using ZuneCommon.Game;

namespace MidiBard.PartySync;

/// <summary>
/// A track given to a performer. <paramref name="Track"/> is 0-based (1-based in the message).
/// <paramref name="Instrument"/> is the performer's, the same in all their tracks: they equip the one of their first track.
/// <paramref name="Transpose"/> is null when it is the one in the track name, which every client reads from the midi file.
/// <paramref name="Guitar"/> is the guitar of this track when the performer has one equipped and it is neither theirs
/// (first track) nor the one in the track name: the one instrument that changes (its tone) between tracks.
/// </summary>
internal readonly record struct TrackPart(string Performer, int Track, uint Instrument, int? Transpose, uint? Guitar = null);

/// <summary>One "tracks" message; a setup too long for one chat line comes in <paramref name="PageCount"/> of them.</summary>
/// <param name="SongNumber">1-based number of the song in the leader's playlist, 0 when the song is not from the playlist.</param>
/// <param name="SongHash">Hash of its file name (<see cref="PlaylistSongLocator"/>), null when not sent.</param>
internal sealed record TrackSetupMessage(int SongNumber, string? SongHash, int Page, int PageCount, IReadOnlyList<TrackPart> Parts);

/// <summary>
/// The track setup of a song as party chat text: "tracks 12 7f3a2 k2f0:i5:1,2t+12 x9a1:i11:3" is song 12 (file name hash 7f3a2), instrument 5
/// with tracks 1 and 2 (transposed +12) for performer k2f0, and instrument 11 with track 3 for x9a1. Tracks left out
/// are disabled; a transpose left out is the one of the track name.
/// "k2f0:i26:1,2i25" gives track 2 another guitar tone than its name does. A long setup is split in pages: "tracks 12 7f3a2 p1/2 ...".
/// </summary>
internal static partial class TrackSetup
{
    public const string Command = "tracks";

    // the chat box takes 500 bytes, "/p mb " included
    public const int MaxCommandLength = 480;

    [GeneratedRegex(@"^([^:]+):i(\d{1,3}):(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PerformerRegex();

    [GeneratedRegex(@"^(\d{1,3})(?:i(\d{1,3}))?(?:t([+-]\d{1,3}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex PartRegex();

    [GeneratedRegex(@"^p(\d{1,2})/(\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex PageRegex();

    [GeneratedRegex(@"^[0-9a-z]{5}$", RegexOptions.CultureInvariant)]
    private static partial Regex SongHashRegex();

    /// <summary>
    /// A short code for a character, the same on every client: party members are listed in a different order on each
    /// one, and content ids stay out of chat.
    /// </summary>
    public static string PerformerCode(string name, uint homeWorldId) => ShortCode.Of($"{name}@{homeWorldId}", 4);

    public static string PerformerCode(PartyMember member) => PerformerCode(member.Name, member.HomeWorldId);

    /// <summary>The enabled tracks of <paramref name="config"/> and who of <paramref name="party"/> plays each one.</summary>
    /// <param name="byTrackName">The setup the track names give (<see cref="MidiFileConfigManager.GetMidiConfigFromTrack"/>).</param>
    /// <param name="performerOf">The content id of the party member who plays the track, 0 for nobody.</param>
    public static List<TrackPart> GetParts(MidiFileConfig config, MidiFileConfig byTrackName, PartySnapshot party, Func<DbTrack, ulong> performerOf)
    {
        var parts = new List<TrackPart>();
        var instruments = new Dictionary<string, uint>();
        for (var i = 0; i < config.Tracks.Count; i++)
        {
            var track = config.Tracks[i];
            if (!track.Enabled || !party.TryGet(performerOf(track), out var member))
                continue;

            var code = PerformerCode(member);
            var isFirst = instruments.TryAdd(code, track.Instrument);
            var instrument = instruments[code];
            var named = byTrackName.Tracks.ElementAtOrDefault(i);
            var changesGuitar = !isFirst && track.Instrument != named?.Instrument &&
                                GuitarInstruments.IsGuitar(instrument) && GuitarInstruments.IsGuitar(track.Instrument);
            parts.Add(new TrackPart(
                code,
                i,
                instrument,
                track.Transpose == named?.Transpose ? null : track.Transpose,
                changesGuitar ? track.Instrument : null));
        }

        return parts;
    }

    /// <summary>
    /// Changes <paramref name="config"/> to the received setup: only the tracks in <paramref name="parts"/> stay enabled.
    /// False, with nothing changed, when it names a track the song does not have (another midi file).
    /// </summary>
    /// <param name="byTrackName">
    /// The setup the track names give: the transposes left out, and the instrument of a performer's further tracks
    /// (with a guitar and the tone "override by track", it is the tone of the track).
    /// </param>
    public static bool TryApply(MidiFileConfig config, MidiFileConfig byTrackName, IReadOnlyList<TrackPart> parts, PartySnapshot party)
    {
        if (parts.Any(p => p.Track >= config.Tracks.Count || p.Track >= byTrackName.Tracks.Count))
            return false;

        foreach (var track in config.Tracks)
            track.Enabled = false;

        var equipped = new HashSet<string>();
        foreach (var part in parts)
        {
            var performer = party.Members.FirstOrDefault(m => PerformerCode(m) == part.Performer);
            if (performer.ContentId == 0)
                continue;

            var track = config.Tracks[part.Track];
            track.Enabled = true;
            var named = byTrackName.Tracks[part.Track];
            track.Instrument = equipped.Add(part.Performer) ? part.Instrument : part.Guitar ?? named.Instrument;
            track.Transpose = part.Transpose ?? named.Transpose;
            track.AssignedCids = [performer.ContentId];
        }

        return true;
    }

    /// <summary>The chat commands (without the "mb" prefix) that send the setup.</summary>
    /// <param name="song">The song as <see cref="PlaylistSongLocator.Reference"/> gives it: "12 7f3a2".</param>
    public static List<string> Format(string song, IEnumerable<TrackPart> parts, int maxLength = MaxCommandLength)
    {
        // room for the page token of a split setup
        var headLength = $"{Command} {song} p99/99".Length;
        var pages = new List<StringBuilder> { new() };
        foreach (var performer in parts.GroupBy(p => p.Performer))
        {
            var open = false;
            var head = string.Create(CultureInfo.InvariantCulture, $" {performer.Key}:i{performer.First().Instrument}:");
            foreach (var part in performer)
            {
                var text = (part.Track + 1).ToString(CultureInfo.InvariantCulture);
                if (part.Guitar is { } guitar)
                    text += "i" + guitar.ToString(CultureInfo.InvariantCulture);
                if (part.Transpose is { } transpose)
                    text += "t" + transpose.ToString("+0;-0", CultureInfo.InvariantCulture);

                var next = open ? $",{text}" : head + text;
                if (headLength + pages[^1].Length + next.Length > maxLength)
                {
                    pages.Add(new StringBuilder());
                    next = head + text;
                }

                pages[^1].Append(next);
                open = true;
            }
        }

        return pages
            .Select((page, i) => pages.Count == 1
                ? $"{Command} {song}{page}"
                : $"{Command} {song} p{i + 1}/{pages.Count}{page}")
            .ToList();
    }

    /// <summary>Reads what follows "tracks"; null when it is not a valid setup.</summary>
    public static TrackSetupMessage? Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var songNumber))
            return null;

        int page = 1, pageCount = 1, next = 1;
        string? songHash = null;
        if (args.Count > next && SongHashRegex().IsMatch(args[next]))
            songHash = args[next++];

        if (args.Count > next && PageRegex().Match(args[next]) is { Success: true } pageMatch)
        {
            page = int.Parse(pageMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            pageCount = int.Parse(pageMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            if (page < 1 || page > pageCount)
                return null;
            next++;
        }

        var parts = new List<TrackPart>();
        foreach (var arg in args.Skip(next))
        {
            var performer = PerformerRegex().Match(arg);
            if (!performer.Success)
                return null;

            var instrument = uint.Parse(performer.Groups[2].Value, CultureInfo.InvariantCulture);
            foreach (var text in performer.Groups[3].Value.Split(','))
            {
                var match = PartRegex().Match(text);
                if (!match.Success)
                    return null;

                var track = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
                if (track < 0)
                    return null;

                parts.Add(new TrackPart(
                    performer.Groups[1].Value,
                    track,
                    instrument,
                    match.Groups[3].Success
                        ? int.Parse(match.Groups[3].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
                        : null,
                    match.Groups[2].Success
                        ? uint.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)
                        : null));
            }
        }

        return new TrackSetupMessage(songNumber, songHash, page, pageCount, parts);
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
            (_pages.Count > 0 && (_pages[0].SongNumber != message.SongNumber || _pages[0].SongHash != message.SongHash || _pages[0].PageCount != message.PageCount)))
        {
            _pages.Clear();
            return null;
        }

        _pages.Add(message);
        if (_pages.Count < message.PageCount)
            return null;

        var whole = new TrackSetupMessage(message.SongNumber, message.SongHash, 1, 1, _pages.SelectMany(p => p.Parts).ToList());
        _pages.Clear();
        return whole;
    }
}
