using System.Collections.Generic;

namespace MidiBard.LiveInput;

/// <summary>A key of the live computer keyboard: its virtual-key code and the semitone it plays above the octave's C.</summary>
public sealed class LiveComputerKey
{
    public int Vk;
    public int Semitone;
}

/// <summary>The default layout of the live computer keyboard and the names shown for its notes.</summary>
internal static class LiveComputerKeyboard
{
    public const int DefaultOctaveDownKey = 0x5A; // Z
    public const int DefaultOctaveUpKey = 0x58;   // X
    /// <summary>Three octaves and the C above, like the game's C3-C6 (37 notes, 0-36 semitones above the octave's C).</summary>
    public const int MaxSemitone = 36;

    /// <summary>Two rows like a DAW: A = C, W = C#, S = D ... ; = E of the next octave.</summary>
    public static readonly IReadOnlyList<LiveComputerKey> DefaultKeys =
    [
        new() { Vk = 0x41, Semitone = 0 },  // A
        new() { Vk = 0x57, Semitone = 1 },  // W
        new() { Vk = 0x53, Semitone = 2 },  // S
        new() { Vk = 0x45, Semitone = 3 },  // E
        new() { Vk = 0x44, Semitone = 4 },  // D
        new() { Vk = 0x46, Semitone = 5 },  // F
        new() { Vk = 0x54, Semitone = 6 },  // T
        new() { Vk = 0x47, Semitone = 7 },  // G
        new() { Vk = 0x59, Semitone = 8 },  // Y
        new() { Vk = 0x48, Semitone = 9 },  // H
        new() { Vk = 0x55, Semitone = 10 }, // U
        new() { Vk = 0x4A, Semitone = 11 }, // J
        new() { Vk = 0x4B, Semitone = 12 }, // K
        new() { Vk = 0x4F, Semitone = 13 }, // O
        new() { Vk = 0x4C, Semitone = 14 }, // L
        new() { Vk = 0x50, Semitone = 15 }, // P
        new() { Vk = 0xBA, Semitone = 16 }, // ;
    ];

    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>The note's name without the octave: "C", "F#".</summary>
    public static string NoteName(int semitone) => Names[semitone % 12];

    /// <summary>"C", "F#", "D +1" (one octave above the current one).</summary>
    public static string SemitoneName(int semitone) =>
        semitone < 12 ? Names[semitone % 12] : $"{Names[semitone % 12]} +{semitone / 12}";
}
