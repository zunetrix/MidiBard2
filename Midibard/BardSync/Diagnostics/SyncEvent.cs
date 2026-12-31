using System;
using System.Collections.Generic;

namespace MidiBard.BardSync.Diagnostics;

internal enum SyncEventKind
{
    /// <summary>MidiBard pressed a performance key on this client.</summary>
    KeyDown,
    /// <summary>MidiBard released a performance key on this client.</summary>
    KeyUp,
    /// <summary>This client sent a solo packet.</summary>
    Sent,
    /// <summary>A solo packet of another performer arrived.</summary>
    Received,
    /// <summary>The game started an instrument sound (any performer, told apart by position).</summary>
    Sound,
    /// <summary>Position of a performer, to tell whose sound was played.</summary>
    Actor,
    /// <summary>A silent event was tried: <see cref="SyncEvent.Text"/> is the probe, <see cref="SyncEvent.Key"/> its goal.</summary>
    Probe,
    /// <summary>This client delays its notes by <see cref="SyncEvent.Key"/> ms for the rest of the burst.</summary>
    Delay,
    /// <summary>Bard Sync: this client said that its send session opened.</summary>
    Opening,
    /// <summary>Bard Sync: this client reported when the session of another one arrived.</summary>
    Arrival,
    /// <summary>Bard Sync: the host decided the correction of a performer.</summary>
    Decided,
    /// <summary>Bard Sync: this performer got its correction.</summary>
    Anchor,
    /// <summary>Bard Sync: the song started, stopped or changed.</summary>
    Session,
    /// <summary>Bard Sync: this performer started or ended the change to the instrument <see cref="SyncEvent.Key"/> (0 = put away).</summary>
    Instrument,
}

/// <summary>One observation, in <see cref="SyncClock"/> time of the client that made it.</summary>
internal sealed record SyncEvent(double TimeMs, SyncEventKind Kind)
{
    /// <summary>Entity of the performer; 0 when unknown (sounds).</summary>
    public uint Source { get; init; }

    /// <summary>Performance key (0-36) for key events; the game's own note argument for sounds.</summary>
    public int Key { get; init; } = -1;

    public byte[] Notes { get; init; } = [];
    public byte[] Tones { get; init; } = [];

    /// <summary>Sound path, or performer name.</summary>
    public string Text { get; init; } = "";

    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
}

/// <summary>What one client observed during one recording.</summary>
internal sealed record SyncRecording(string Machine, uint EntityId, string Name, IReadOnlyList<SyncEvent> Events);

/// <summary>Layout of the game's solo packets: 10 slots of about 50 ms.</summary>
internal static class SoloPacket
{
    public const int SlotCount = 10;
    public const int SlotMs = SyncGridTracker.SlotMs;
    public const int PeriodMs = SyncGridTracker.PacketPeriodMs;

    /// <summary>Packet note of performance key 0.</summary>
    public const int KeyNoteBase = 24;

    public const byte Empty = 0xFF;
    public const byte Release = 0xFE;

    public static bool IsNote(byte value) => value is not (Empty or Release);

    /// <summary>The notes played in a packet, as (slot, key).</summary>
    public static IEnumerable<(int Slot, int Key)> ReadNotes(byte[] notes)
    {
        for (var slot = 0; slot < Math.Min(notes.Length, SlotCount); slot++)
        {
            if (IsNote(notes[slot]))
                yield return (slot, notes[slot] - KeyNoteBase);
        }
    }
}
