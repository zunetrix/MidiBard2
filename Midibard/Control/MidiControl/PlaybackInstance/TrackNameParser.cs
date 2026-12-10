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

    /// <summary>
    /// The names a track name can carry for each instrument. Latin names are matched as whole words, written
    /// together or apart, in any case: "Bass Drum", "BassDrum", "bass drum" and "BASSDRUM" are all the bass drum,
    /// but "Harpsichord" is not the harp. Chinese names are matched anywhere in the name (no word breaks).
    /// "Program" alone stands for the electric guitar: the Program prefix only exists for guitars, whose
    /// ProgramChange events pick the tone (see <see cref="IsProgramElectricGuitar"/>).
    /// </summary>
    private static readonly (uint InstrumentId, string[] Names)[] InstrumentNames =
    [
        (PerformInstruments.Harp, ["harp", "竖琴"]),
        (PerformInstruments.Piano, ["piano", "钢琴"]),
        (PerformInstruments.Lute, ["lute", "鲁特"]),
        (PerformInstruments.Fiddle, ["fiddle", "提琴拨弦"]),
        (PerformInstruments.Flute, ["flute", "长笛"]),
        (PerformInstruments.Oboe, ["oboe", "双簧管"]),
        (PerformInstruments.Clarinet, ["clarinet", "单簧管"]),
        (PerformInstruments.Fife, ["fife", "横笛"]),
        (PerformInstruments.Panpipes, ["panpipes", "排箫"]),
        (PerformInstruments.Timpani, ["timpani", "定音鼓"]),
        (PerformInstruments.Bongo, ["bongo", "邦戈鼓"]),
        (PerformInstruments.BassDrum, ["bassdrum", "低音鼓"]),
        (PerformInstruments.SnareDrum, ["snaredrum", "snare", "小军鼓", "军鼓"]),
        (PerformInstruments.Cymbal, ["cymbal", "镲"]),
        (PerformInstruments.Trumpet, ["trumpet", "小号"]),
        (PerformInstruments.Trombone, ["trombone", "长号"]),
        (PerformInstruments.Tuba, ["tuba", "大号"]),
        (PerformInstruments.Horn, ["horn", "圆号"]),
        (PerformInstruments.Saxophone, ["saxophone", "sax", "萨克斯"]),
        (PerformInstruments.Violin, ["violin", "小提琴"]),
        (PerformInstruments.Viola, ["viola", "中提琴"]),
        (PerformInstruments.Cello, ["cello", "大提琴"]),
        (PerformInstruments.DoubleBass, ["doublebass", "contrabass", "低音提琴"]),
        (GuitarInstruments.Overdriven, ["electricguitaroverdriven", "electricguitar", "programelectricguitar", "program", "过载"]),
        (GuitarInstruments.Clean, ["electricguitarclean", "清音"]),
        (GuitarInstruments.Muted, ["electricguitarmuted", "闷音"]),
        (GuitarInstruments.PowerChords, ["electricguitarpowerchords", "重力"]),
        (GuitarInstruments.Special, ["electricguitarspecial", "特殊奏法"]),
    ];

    // the most words a latin name spans ("electric guitar power chords")
    private const int MaxNameWords = 4;

    private static readonly Dictionary<string, uint> LatinNames = InstrumentNames
        .SelectMany(entry => entry.Names.Where(IsLatin).Select(name => (name, entry.InstrumentId)))
        .ToDictionary(pair => pair.name, pair => pair.InstrumentId);

    // longest first, so "小军鼓" wins over "军鼓"
    private static readonly (string Name, uint InstrumentId)[] ChineseNames = InstrumentNames
        .SelectMany(entry => entry.Names.Where(name => !IsLatin(name)).Select(name => (name, entry.InstrumentId)))
        .OrderByDescending(pair => pair.name.Length)
        .ToArray();

    // words of a track name: letter runs, also split at case changes ("ElectricGuitarClean" = electric guitar clean)
    private static readonly Regex WordPattern = new(@"\p{Lu}?\p{Ll}+|\p{Lu}+(?!\p{Ll})", RegexOptions.Compiled);

    private static bool IsLatin(string name) => name.All(c => c < 0x2E80);

    /// <summary>The names a track name can contain to switch to this instrument (see <see cref="InstrumentNames"/>).</summary>
    public static IReadOnlyList<string> GetAcceptedNames(uint instrumentId) =>
        InstrumentNames.Where(entry => entry.InstrumentId == instrumentId).SelectMany(entry => entry.Names).ToList();

    /// <summary>
    /// The instrument a track name asks for: the first instrument name in it (from the left; at the same place the
    /// one with the most words), or <paramref name="defaultInstrumentId"/> (when above 0) if it has none.
    /// </summary>
    public static uint? GetInstrumentId(string trackName, uint? defaultInstrumentId = null)
    {
        var instrumentId = FindLatinInstrumentName(trackName ?? string.Empty) ?? FindChineseInstrumentName(trackName ?? string.Empty);
        if (instrumentId == null && defaultInstrumentId is > 0)
            instrumentId = defaultInstrumentId;
        return instrumentId;
    }

    private static uint? FindLatinInstrumentName(string trackName)
    {
        var words = WordPattern.Matches(trackName).Select(match => match.Value.ToLowerInvariant()).ToArray();
        for (var start = 0; start < words.Length; start++)
        {
            for (var count = Math.Min(MaxNameWords, words.Length - start); count > 0; count--)
            {
                if (LatinNames.TryGetValue(string.Concat(words.AsSpan(start, count)), out var instrumentId))
                    return instrumentId;
            }
        }
        return null;
    }

    private static uint? FindChineseInstrumentName(string trackName)
    {
        uint? found = null;
        var foundAt = int.MaxValue;
        foreach (var (name, instrumentId) in ChineseNames)
        {
            var index = trackName.IndexOf(name, StringComparison.Ordinal);
            if (index >= 0 && index < foundAt)
            {
                found = instrumentId;
                foundAt = index;
            }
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
