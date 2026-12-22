using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using MidiBard.Control;

namespace MidiBard;

/// <summary>
/// What a track name asks for: the instrument ("Piano", "Bass Drum", "ElectricGuitarClean"), the octave modifier
/// ("+1", "-2") and the Program electric guitar ("ProgramElectricGuitar"). Shared by playback, the editor preview,
/// the ensemble assignment and the instrument switch command, so they all read a name the same way.
/// </summary>
public static class TrackNameParser
{
    #region Instrument from the track name

    // words of a track name: letter runs, also split at case changes ("ElectricGuitarClean" = electric guitar clean)
    private static readonly Regex WordPattern = new(@"\p{Lu}?\p{Ll}+|\p{Lu}+(?!\p{Ll})", RegexOptions.Compiled);

    /// <summary>
    /// The fixed name of each instrument: the English track name ("BassDrum", "ElectricGuitarClean"), the one
    /// everybody writes. Names are matched as whole words, written together or apart, in any case: "Bass Drum",
    /// "BassDrum", "bass drum" and "BASSDRUM" are all the bass drum, but "Harpsichord" is not the harp. Names that
    /// are not latin (Chinese, Japanese) are matched anywhere in the track name.
    /// </summary>
    private static readonly (uint InstrumentId, string Name)[] CanonicalNames =
    [
        (PerformInstruments.Harp, "Harp"),
        (PerformInstruments.Piano, "Piano"),
        (PerformInstruments.Lute, "Lute"),
        (PerformInstruments.Fiddle, "Fiddle"),
        (PerformInstruments.Flute, "Flute"),
        (PerformInstruments.Oboe, "Oboe"),
        (PerformInstruments.Clarinet, "Clarinet"),
        (PerformInstruments.Fife, "Fife"),
        (PerformInstruments.Panpipes, "Panpipes"),
        (PerformInstruments.Timpani, "Timpani"),
        (PerformInstruments.Bongo, "Bongo"),
        (PerformInstruments.BassDrum, "BassDrum"),
        (PerformInstruments.SnareDrum, "SnareDrum"),
        (PerformInstruments.Cymbal, "Cymbal"),
        (PerformInstruments.Trumpet, "Trumpet"),
        (PerformInstruments.Trombone, "Trombone"),
        (PerformInstruments.Tuba, "Tuba"),
        (PerformInstruments.Horn, "Horn"),
        (PerformInstruments.Saxophone, "Saxophone"),
        (PerformInstruments.Violin, "Violin"),
        (PerformInstruments.Viola, "Viola"),
        (PerformInstruments.Cello, "Cello"),
        (PerformInstruments.DoubleBass, "DoubleBass"),
        (GuitarInstruments.Overdriven, "ElectricGuitarOverdriven"),
        (GuitarInstruments.Clean, "ElectricGuitarClean"),
        (GuitarInstruments.Muted, "ElectricGuitarMuted"),
        (GuitarInstruments.PowerChords, "ElectricGuitarPowerChords"),
        (GuitarInstruments.Special, "ElectricGuitarSpecial"),
    ];

    /// <summary>
    /// "Program" and "ProgramElectricGuitar" stand for the electric guitar whose tone follows the ProgramChange
    /// events (see <see cref="IsProgramElectricGuitar"/>). Fixed and not shown: without them that guitar mode breaks.
    /// </summary>
    private static readonly (uint InstrumentId, string Name)[] ProgramGuitarNames =
    [
        (GuitarInstruments.Overdriven, "ProgramElectricGuitar"),
        (GuitarInstruments.Overdriven, "Program"),
    ];

    /// <summary>
    /// The aliases a new configuration starts with (<see cref="CreateDefaultAliases"/>): other ways to write the
    /// instruments, and names in common use for the drums and the guitar tones.
    /// </summary>
    private static readonly (uint InstrumentId, string[] Names)[] DefaultAliases =
    [
        (PerformInstruments.Bongo, ["Bongos"]),
        (PerformInstruments.BassDrum, ["BassDrums", "Kick"]),
        (PerformInstruments.SnareDrum, ["SnareDrums", "Snare"]),
        (PerformInstruments.Cymbal, ["Cymbals"]),
        (PerformInstruments.Saxophone, ["Sax"]),
        (PerformInstruments.DoubleBass, ["Contrabass"]),
        (GuitarInstruments.Overdriven, ["ElectricGuitar", "Overdriven", "Overdrive", "OD"]),
        (GuitarInstruments.Clean, ["Clean"]),
        (GuitarInstruments.Muted, ["Muted", "Mute"]),
        (GuitarInstruments.PowerChords, ["PowerChords", "Power"]),
        (GuitarInstruments.Special, ["Special"]),
    ];

    /// <summary>
    /// The names the Chinese community writes (<see cref="CreateChineseAliases"/>): added on request from Settings >
    /// Performance > Track names, and for configurations from before they left the defaults. The other languages
    /// come from the game data (InstrumentHelper.GetGameInstrumentNames); the global client has no Chinese sheet, so
    /// the names of the CN client's Perform sheet are listed here, with the short forms the files use.
    /// </summary>
    private static readonly (uint InstrumentId, string[] Names)[] ChineseAliases =
    [
        (PerformInstruments.Harp, ["竖琴"]),
        (PerformInstruments.Piano, ["钢琴"]),
        (PerformInstruments.Lute, ["鲁特琴", "鲁特"]),
        (PerformInstruments.Fiddle, ["提琴拨弦"]),
        (PerformInstruments.Flute, ["长笛"]),
        (PerformInstruments.Oboe, ["双簧管"]),
        (PerformInstruments.Clarinet, ["单簧管"]),
        (PerformInstruments.Fife, ["横笛"]),
        (PerformInstruments.Panpipes, ["排箫"]),
        (PerformInstruments.Timpani, ["定音鼓"]),
        (PerformInstruments.Bongo, ["邦戈鼓"]),
        (PerformInstruments.BassDrum, ["低音鼓"]),
        (PerformInstruments.SnareDrum, ["小军鼓", "军鼓"]),
        (PerformInstruments.Cymbal, ["镲"]),
        (PerformInstruments.Trumpet, ["小号"]),
        (PerformInstruments.Trombone, ["长号"]),
        (PerformInstruments.Tuba, ["大号"]),
        (PerformInstruments.Horn, ["圆号"]),
        (PerformInstruments.Saxophone, ["萨克斯管", "萨克斯"]),
        (PerformInstruments.Violin, ["小提琴"]),
        (PerformInstruments.Viola, ["中提琴"]),
        (PerformInstruments.Cello, ["大提琴"]),
        (PerformInstruments.DoubleBass, ["低音提琴"]),
        (GuitarInstruments.Overdriven, ["电吉他：过载", "过载"]),
        (GuitarInstruments.Clean, ["电吉他：清音", "清音"]),
        (GuitarInstruments.Muted, ["电吉他：闷音", "闷音"]),
        (GuitarInstruments.PowerChords, ["电吉他：重力和弦", "重力和弦", "重力"]),
        (GuitarInstruments.Special, ["电吉他：特殊奏法", "特殊奏法"]),
    ];

    /// <summary>
    /// Names looked up as a set: latin names by their key (words joined, lower case), the others in a list,
    /// longest first so "小军鼓" wins over "军鼓".
    /// </summary>
    private sealed record NameTable(Dictionary<string, uint> Latin, (string Name, uint InstrumentId)[] Other, int MaxWords)
    {
        public static NameTable Build(IEnumerable<(uint InstrumentId, string Name)> names, Func<string, bool>? skip = null)
        {
            var latin = new Dictionary<string, uint>();
            var other = new List<(string Name, uint InstrumentId)>();
            var maxWords = 0;
            foreach (var (instrumentId, name) in names)
            {
                var key = GetAliasKey(name);
                if (key.Length == 0 || skip?.Invoke(key) == true)
                    continue;

                if (IsLatin(key))
                {
                    if (latin.TryAdd(key, instrumentId))
                        maxWords = Math.Max(maxWords, SplitWords(name).Length);
                }
                else if (!other.Any(item => item.Name == key))
                {
                    other.Add((key, instrumentId));
                }
            }

            return new NameTable(latin, other.OrderByDescending(item => item.Name.Length).ToArray(), maxWords);
        }

        public bool Contains(string key) => Latin.ContainsKey(key) || Other.Any(item => item.Name == key);

        public NameMatch? Find(string trackName, string[] words, MatchCollection wordMatches)
            => FindLatinName(words, wordMatches, Latin, MaxWords) ?? FindOtherName(trackName, Other);
    }

    /// <summary>An instrument name found in a track name: the instrument, and where its name is in the track name.</summary>
    private readonly record struct NameMatch(uint InstrumentId, int Index, int Length);

    private static bool IsLatin(string name) => name.All(c => c < 0x2E80);

    // The game's instrument names in the client language, when they differ from the English names: the names
    // MidiBard writes on a German or Japanese client. Fixed, like the English names (see SetClientNames).
    private static volatile Dictionary<uint, string> _clientNames = new();

    // the English names, the Program guitar names and the client names
    private static volatile NameTable _fixedNames = BuildFixedNames();

    // the last aliases given to SetAliases (null = the defaults), kept to rebuild when the client names change
    private static IReadOnlyDictionary<uint, List<string>>? _aliasSource;
    private static volatile NameTable _aliases = BuildAliases(null);

    private static NameTable BuildFixedNames()
        => NameTable.Build(CanonicalNames
            .Concat(ProgramGuitarNames)
            .Concat(_clientNames.Select(pair => (pair.Key, pair.Value))));

    private static NameTable BuildAliases(IReadOnlyDictionary<uint, List<string>>? aliases)
        => NameTable.Build(
            (aliases ?? CreateDefaultAliases())
                .OrderBy(pair => pair.Key)
                .SelectMany(pair => (pair.Value ?? []).Select(name => (pair.Key, name))),
            skip: key => _fixedNames.Contains(key));

    /// <summary>
    /// Uses these aliases, by instrument (null = the defaults, <see cref="CreateDefaultAliases"/>). Call it when the
    /// configuration is loaded, edited or synced. Aliases are matched like the fixed names, but only when the track
    /// name has none of those: "Power Ballad Piano" stays a piano. An alias that is a fixed name or that an earlier
    /// instrument already has is skipped.
    /// </summary>
    public static void SetAliases(IReadOnlyDictionary<uint, List<string>>? aliases)
    {
        _aliasSource = aliases;
        _aliases = BuildAliases(aliases);
    }

    /// <summary>
    /// The game's instrument names in the client language (instrument id, track name form). The ones that are not
    /// the English name become fixed names too, so the names MidiBard writes on any client switch the instrument.
    /// </summary>
    public static void SetClientNames(IEnumerable<(uint InstrumentId, string Name)> names)
    {
        _clientNames = names
            .Where(item => CanonicalNames.Any(canonical => canonical.InstrumentId == item.InstrumentId))
            .Where(item => GetAliasKey(item.Name).Length > 0 &&
                           GetAliasKey(item.Name) != GetAliasKey(GetCanonicalName(item.InstrumentId)))
            .GroupBy(item => item.InstrumentId)
            .ToDictionary(group => group.Key, group => group.First().Name.Trim());
        _fixedNames = BuildFixedNames();
        _aliases = BuildAliases(_aliasSource);
    }

    /// <summary>The fixed English name of an instrument ("BassDrum"); empty for an unknown id.</summary>
    public static string GetCanonicalName(uint instrumentId)
        => CanonicalNames.FirstOrDefault(item => item.InstrumentId == instrumentId).Name ?? string.Empty;

    /// <summary>The game's name of an instrument in the client language when it is not the English one, else null.</summary>
    public static string? GetClientName(uint instrumentId)
        => _clientNames.TryGetValue(instrumentId, out var name) ? name : null;

    /// <summary>
    /// Raise it when <see cref="DefaultAliases"/> gets new names: configurations saved before add the ones they lack
    /// (Configuration.ApplyTrackNameAliases).
    /// </summary>
    public const int DefaultAliasesVersion = 1;

    /// <summary>The Chinese names, by instrument (a new copy to add to the aliases).</summary>
    public static Dictionary<uint, List<string>> CreateChineseAliases()
        => ChineseAliases.ToDictionary(entry => entry.InstrumentId, entry => entry.Names.ToList());

    /// <summary>The aliases a new configuration starts with, by instrument (a new copy to edit).</summary>
    public static Dictionary<uint, List<string>> CreateDefaultAliases()
        => DefaultAliases.ToDictionary(entry => entry.InstrumentId, entry => entry.Names.ToList());

    /// <summary>
    /// Whether <paramref name="alias"/> can be added to <paramref name="instrumentId"/>: not empty, not a fixed
    /// name (those always work) and not in <paramref name="aliases"/> already (for any instrument; the one that
    /// has it is <paramref name="owner"/>).
    /// </summary>
    public static TrackNameAliasProblem CheckAlias(
        string alias, uint instrumentId, IReadOnlyDictionary<uint, List<string>> aliases, out uint owner)
    {
        owner = 0;
        var key = GetAliasKey(alias);
        if (key.Length == 0)
            return TrackNameAliasProblem.Empty;
        if (_fixedNames.Contains(key))
            return TrackNameAliasProblem.BuiltIn;
        foreach (var (id, names) in aliases)
        {
            if (names == null || !names.Any(name => GetAliasKey(name) == key))
                continue;
            owner = id;
            return id == instrumentId ? TrackNameAliasProblem.Duplicate : TrackNameAliasProblem.Taken;
        }
        return TrackNameAliasProblem.None;
    }

    /// <summary>The instrument whose fixed name this is ("BassDrum", "Electric Guitar: Clean"), else null.</summary>
    public static uint? GetBuiltInInstrumentId(string name)
    {
        var key = GetAliasKey(name);
        var fixedNames = _fixedNames;
        if (key.Length == 0)
            return null;
        if (fixedNames.Latin.TryGetValue(key, out var instrumentId))
            return instrumentId;
        return fixedNames.Other.FirstOrDefault(item => item.Name == key) is { Name: not null } other ? other.InstrumentId : null;
    }

    // How names are compared: latin names as their words, joined and in lower case ("Power Chords" = "powerchords");
    // other names as written, trimmed.
    private static string GetAliasKey(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return IsLatin(trimmed) ? string.Concat(SplitWords(trimmed)) : trimmed;
    }

    private static string[] SplitWords(string name)
        => WordPattern.Matches(name).Select(match => match.Value.ToLowerInvariant()).ToArray();

    /// <summary>
    /// The instrument a track name asks for: the first fixed name in it (from the left; at the same place the one
    /// with the most words), else the first alias in it (see <see cref="SetAliases"/>), or
    /// <paramref name="defaultInstrumentId"/> (when above 0) if it has neither.
    /// </summary>
    public static uint? GetInstrumentId(string trackName, uint? defaultInstrumentId = null)
    {
        var instrumentId = FindName(trackName ?? string.Empty)?.InstrumentId;
        if (instrumentId == null && defaultInstrumentId is > 0)
            instrumentId = defaultInstrumentId;
        return instrumentId;
    }

    /// <summary>
    /// Like <see cref="GetInstrumentId"/>, and where the instrument's name is in the track name: "bass Drum +2"
    /// gives the bass drum, at 0 for 9 characters. False when the track name has no instrument name.
    /// </summary>
    public static bool TryFindInstrumentName(string trackName, out uint instrumentId, out int index, out int length)
    {
        var match = FindName(trackName ?? string.Empty);
        instrumentId = match?.InstrumentId ?? 0;
        index = match?.Index ?? 0;
        length = match?.Length ?? 0;
        return match != null;
    }

    /// <summary>
    /// Whether the instrument of a track name comes from an alias ("Bass Drums", "Sax +1"), not from a fixed name
    /// ("Flute b", "Piano Left Hand"). False when the name has no instrument.
    /// </summary>
    public static bool IsInstrumentFromAlias(string trackName)
    {
        var name = trackName ?? string.Empty;
        var wordMatches = WordPattern.Matches(name);
        var words = new string[wordMatches.Count];
        for (var i = 0; i < words.Length; i++)
            words[i] = wordMatches[i].Value.ToLowerInvariant();
        return _fixedNames.Find(name, words, wordMatches) == null && _aliases.Find(name, words, wordMatches) != null;
    }

    private static NameMatch? FindName(string trackName)
    {
        var wordMatches = WordPattern.Matches(trackName);
        var words = new string[wordMatches.Count];
        for (var i = 0; i < words.Length; i++)
            words[i] = wordMatches[i].Value.ToLowerInvariant();
        return _fixedNames.Find(trackName, words, wordMatches) ?? _aliases.Find(trackName, words, wordMatches);
    }

    private static NameMatch? FindLatinName(string[] words, MatchCollection wordMatches, Dictionary<string, uint> names, int maxWords)
    {
        if (names.Count == 0)
            return null;

        for (var start = 0; start < words.Length; start++)
        {
            for (var count = Math.Min(maxWords, words.Length - start); count > 0; count--)
            {
                if (names.TryGetValue(string.Concat(words.AsSpan(start, count)), out var instrumentId))
                {
                    var first = wordMatches[start];
                    var last = wordMatches[start + count - 1];
                    return new NameMatch(instrumentId, first.Index, last.Index + last.Length - first.Index);
                }
            }
        }
        return null;
    }

    private static NameMatch? FindOtherName(string trackName, (string Name, uint InstrumentId)[] names)
    {
        NameMatch? found = null;
        foreach (var (name, instrumentId) in names)
        {
            var index = trackName.IndexOf(name, StringComparison.Ordinal);
            if (index >= 0 && index < (found?.Index ?? int.MaxValue))
                found = new NameMatch(instrumentId, index, name.Length);
        }
        return found;
    }

    public static bool IsProgramElectricGuitar(string trackName)
    {
        // Normal playback, editor preview, and tests must agree on this special
        // track name because ProgramElectricGuitarMode only honors ProgramChange
        // events for these tracks.
        return NormalizeTrackName(trackName).StartsWith("programelectricguitar", StringComparison.Ordinal);
    }

    private static readonly Regex SpacesAndColons = new(@"\s+|:", RegexOptions.Compiled);

    private static string NormalizeTrackName(string trackName)
        => SpacesAndColons.Replace(trackName ?? string.Empty, string.Empty).ToLowerInvariant();

    #endregion

    #region Transpose from the track name

    /// <summary>
    /// The octave modifier of a track name: a sign and one digit, the octaves to transpose ("Piano+1", "Lute -2",
    /// "Harp (+1)"). Not after a digit ("Violin 1-2") nor before a digit or a letter ("+12", "Lute-2nd").
    /// </summary>
    private static readonly Regex OctaveModifierPattern = new(@"(?<!\d)([+-])\s*(\d)(?![\d\p{L}])", RegexOptions.Compiled);
    private static readonly Regex ParenthesizedOctaveModifierPattern = new(@"\s*\(\s*[+-]\s*\d\s*\)", RegexOptions.Compiled);
    private static readonly Regex TransposedTrackNamePattern = new(@"\s*\(Transposed\s+[+-]\s*\d+\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RepeatedWhitespacePattern = new(@"\s{2,}", RegexOptions.Compiled);

    /// <summary>The semitones of the track name's octave modifier (the last one when several): +1 = 12, -2 = -24.</summary>
    public static int GetTranspose(string trackName)
    {
        var matches = OctaveModifierPattern.Matches(trackName ?? string.Empty);
        if (matches.Count == 0)
            return 0;

        var last = matches[^1];
        var octaves = last.Groups[2].Value[0] - '0';
        return (last.Groups[1].Value == "-" ? -octaves : octaves) * 12;
    }

    /// <summary>The octave modifier of a track name, written the way MidiBard reads it best ("+1", "-2"); empty without one.</summary>
    public static string GetOctaveSuffix(string trackName)
    {
        var octaves = GetTranspose(trackName) / 12;
        return octaves == 0 ? string.Empty : octaves.ToString("+0;-0");
    }

    /// <summary>The track name without its octave modifiers (the ones <see cref="GetTranspose"/> reads).</summary>
    public static string RemoveTranspose(string trackName)
    {
        var cleaned = trackName ?? string.Empty;
        cleaned = TransposedTrackNamePattern.Replace(cleaned, string.Empty);
        cleaned = ParenthesizedOctaveModifierPattern.Replace(cleaned, string.Empty);
        cleaned = OctaveModifierPattern.Replace(cleaned, string.Empty);
        cleaned = RepeatedWhitespacePattern.Replace(cleaned, " ");
        return cleaned.Trim();
    }

    #endregion
}

/// <summary>Why a name can't be added as a track name alias (see <see cref="TrackNameParser.CheckAlias"/>).</summary>
public enum TrackNameAliasProblem
{
    None,

    /// <summary>No letters.</summary>
    Empty,

    /// <summary>Already an instrument name: it works without an alias.</summary>
    BuiltIn,

    /// <summary>This instrument already has it.</summary>
    Duplicate,

    /// <summary>Another instrument has it.</summary>
    Taken,
}
