using System.Collections.Generic;

namespace MidiBard.LiveInput;

/// <summary>How the live notes are played: each client on its own, or inside a game ensemble.</summary>
public enum LiveMode
{
    Solo = 0,
    Ensemble = 1,
}

/// <summary>What a slot does with notes pressed together: a bard plays one note at a time.</summary>
public enum LiveChordMode
{
    /// <summary>Every note is played as it arrives; each one cuts the one before.</summary>
    Off = 0,

    /// <summary>The notes of a chord are played low to high and the highest stays held, as MIDI playback does.</summary>
    Arpeggio = 1,

    /// <summary>The slots with this mode that accept the same notes share the chord, one note each.</summary>
    Split = 2,
}

/// <summary>How the Host tells chords from melody, and the limits of the chord modes (see <see cref="LiveChordEngine"/>).</summary>
public class LiveChordSettings
{
    /// <summary>Keys pressed at most this many ms apart are one chord. Every note waits this long for the next one.</summary>
    public int GapMs = 25;

    /// <summary>A chord takes no more keys this many ms after its first one, so a fast run is not one long chord.</summary>
    public int MaxMs = 60;

    /// <summary>Arpeggio: the notes played of one chord; the others are dropped.</summary>
    public int ArpeggioMaxNotes = 3;

    /// <summary>Split: a single note this close to a sounding one stays on its part (legato) instead of taking another part.</summary>
    public int LegatoSemitones = 7;

    public LiveChordSettings Clone() => (LiveChordSettings)MemberwiseClone();
}

/// <summary>
/// One part of a live routing: which character plays the notes that match the channels and the note range,
/// with which transpose and instrument. A character may have several slots.
/// </summary>
public class LiveSlot
{
    public bool Enabled = true;

    /// <summary>Free label shown like a track name ("Right hand", "Bass").</summary>
    public string Name = string.Empty;

    /// <summary>The character (ContentId) that plays this slot.</summary>
    public ulong Cid;

    /// <summary>Display name of <see cref="Cid"/>, kept so the slot reads well while that client is offline.</summary>
    public string CharacterName = string.Empty;

    /// <summary>Accepted MIDI channels, bit n = channel n (0–15). All channels by default.</summary>
    public ushort ChannelMask = LiveRouter.AllChannels;

    /// <summary>Lowest accepted MIDI note (inclusive).</summary>
    public int NoteMin = LiveRouter.MinNote;

    /// <summary>Highest accepted MIDI note (inclusive).</summary>
    public int NoteMax = LiveRouter.MaxNote;

    /// <summary>Semitones added to the notes of this slot, before the global transpose.</summary>
    public int Transpose;

    /// <summary>Game instrument (Perform row id, guitar tones included) equipped for this slot; 0 = keep the current one.</summary>
    public uint Instrument;

    /// <summary>What this slot does with chords.</summary>
    public LiveChordMode Chords = LiveChordMode.Off;

    public LiveSlot Clone() => (LiveSlot)MemberwiseClone();
}

/// <summary>A saved live routing: its slots and the mode it starts in.</summary>
public class LiveRoutingPreset
{
    public string Name = "Default";
    public LiveMode DefaultMode = LiveMode.Solo;
    public List<LiveSlot> Slots = new();
    public LiveChordSettings Chords = new();

    public LiveRoutingPreset Clone()
    {
        var clone = (LiveRoutingPreset)MemberwiseClone();
        clone.Slots = Slots.ConvertAll(s => s.Clone());
        clone.Chords = Chords.Clone();
        return clone;
    }
}

/// <summary>The routing presets and the selected one, sent to the other local clients after every edit.</summary>
public class LivePresetsInfo
{
    public List<LiveRoutingPreset> Presets = new();
    public string Selected = string.Empty;

    // The computer keyboard keys, sent with the presets (false from a client that predates them: keep ours)
    public bool HasComputerKeys;
    public List<LiveComputerKey>? ComputerKeys;
    public int OctaveDownKey;
    public int OctaveUpKey;
}

/// <summary>
/// A running live session, sent by the Host to every local client: who forwards the notes, the mode,
/// the routing every client applies, and what each client does on receipt.
/// </summary>
public class LiveSessionInfo
{
    public bool Active;
    public ulong HostCid;
    public string HostName = string.Empty;
    public LiveMode Mode;
    public LiveRoutingPreset Preset = new();

    /// <summary>Jitter buffer: every client plays an event this many ms after the Host received it.</summary>
    public int BufferMs;

    /// <summary>Each client equips the instrument of its first slot on receipt.</summary>
    public bool Equip;

    /// <summary>Ensemble: the party leader begins the ready check on receipt (after equipping).</summary>
    public bool BeginReadyCheck;

    /// <summary>Ensemble: the party leader stops the running ensemble on receipt, with no automatic restart.</summary>
    public bool StopEnsemble;
}
