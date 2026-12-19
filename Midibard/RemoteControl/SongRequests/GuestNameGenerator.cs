using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace MidiBard.RemoteControl;

/// <summary>
/// Names for song requesters who did not type a nickname: "Adjective Noun #TAG", picked from a hash of the
/// requester ID, so the same browser always gets the same name and the secret ID is never shown.
/// The tag (<see cref="Tag"/>) tells apart two people who land on the same words.
/// </summary>
public static class GuestNameGenerator
{
    /// <summary>Longest word kept in a custom list.</summary>
    public const int MaxWordLength = 16;

    /// <summary>Most words kept in a custom list.</summary>
    public const int MaxWords = 200;

    public static readonly IReadOnlyList<string> DefaultAdjectives =
    [
        "Sleepy", "Hungry", "Lost", "Shy", "Dramatic", "Fluffy", "Grumpy", "Sparkly",
        "Tipsy", "Clumsy", "Sassy", "Cozy", "Wiggly", "Chunky", "Bouncy", "Confused",
        "Overdressed", "Glamoured", "AFK", "Pondering", "Fishing", "Crafting", "Dancing", "Wandering",
        "Caffeinated", "Off-key", "Jazzy", "Tone-deaf", "Staccato", "Fortissimo", "Groovy", "Moody",
        "Sneaky", "Legendary", "Unsynced", "Overmelded", "Gil-less", "Greedy", "Sweaty", "Smug",
        "Wipe-prone", "Undergeared", "Housebound", "Emoting", "Tiny", "Mighty", "Feral", "Fancy",
    ];

    public static readonly IReadOnlyList<string> DefaultNouns =
    [
        "Chocobo", "Moogle", "Lalafell", "Cactuar", "Tonberry", "Bomb", "Coeurl", "Morbol",
        "Goobbue", "Namazu", "Fat Cat", "Paissa", "Spriggan", "Ahriman", "Behemoth", "Mandragora",
        "Flan", "Roegadyn", "Miqo'te", "Hrothgar", "Viera", "Au Ra", "Elezen", "Hyur",
        "Bard", "Dancer", "Mammet", "Minion", "Retainer", "Sprout", "Mentor", "Potato",
        "Gigantoad", "Apkallu", "Puk", "Magitek", "Primal", "Tank", "Healer", "Fat Chocobo",
        "Minstrel", "Gil Sink", "Allagan", "Carbuncle", "Kupo", "Ul'dahn", "Lominsan", "Gridanian",
    ];

    /// <summary>The generated name with the default lists.</summary>
    public static string Generate(string requesterId) => Generate(requesterId, null, null);

    /// <summary>
    /// The generated name; empty or missing lists fall back to the defaults.
    /// </summary>
    public static string Generate(string requesterId, IReadOnlyList<string>? adjectives, IReadOnlyList<string>? nouns)
    {
        var hash = Hash(requesterId);
        var adjectiveList = adjectives is { Count: > 0 } ? adjectives : DefaultAdjectives;
        var nounList = nouns is { Count: > 0 } ? nouns : DefaultNouns;

        // Bytes 0-1 are the tag; the words use the next ones so they vary independently of it.
        var adjective = adjectiveList[(hash[2] << 8 | hash[3]) % adjectiveList.Count];
        var noun = nounList[(hash[4] << 8 | hash[5]) % nounList.Count];
        return $"{adjective} {noun} #{Convert.ToHexString(hash, 0, 2)}";
    }

    /// <summary>Short public tag for a requester (4 hex digits); does not reveal the requester ID.</summary>
    public static string Tag(string requesterId) => Convert.ToHexString(Hash(requesterId), 0, 2);

    /// <summary>
    /// Cleans a custom word list: one word per entry, trimmed, clipped, no duplicates.
    /// Returns null when nothing is left, so the defaults apply.
    /// </summary>
    public static List<string>? CleanWords(IEnumerable<string>? words)
    {
        if (words == null)
            return null;

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in words)
        {
            var cleaned = SongRequestQueue.CleanNickname(word);
            if (cleaned.Length > MaxWordLength)
                cleaned = cleaned[..MaxWordLength].TrimEnd();
            if (cleaned.Length == 0 || !seen.Add(cleaned))
                continue;

            result.Add(cleaned);
            if (result.Count >= MaxWords)
                break;
        }

        return result.Count > 0 ? result : null;
    }

    /// <summary>Splits multi-line text (one word per line) into a cleaned list.</summary>
    public static List<string>? ParseWords(string? text)
        => CleanWords(text?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private static byte[] Hash(string requesterId) => SHA256.HashData(Encoding.UTF8.GetBytes(requesterId));
}
