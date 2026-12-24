using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;

namespace MidiBard.LiveInput;

/// <summary>A live event as sent between the local clients: the Host's receive time, its order, and the raw MIDI bytes.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct LiveMidiPacket
{
    /// <summary>When the Host received the event, in <see cref="LiveRouter.NowMs"/> (same clock in every process of the machine).</summary>
    public double TimestampMs;
    public uint Sequence;
    public byte Status;
    public byte Data1;
    public byte Data2;

    /// <summary>The slot (index in the session's preset) that plays the event, or <see cref="LiveRouter.AnySlot"/> to route it by channel and range.</summary>
    public byte Slot;
}

/// <summary>
/// The live routing rules, without side effects: which events are routed, which slots of a preset accept them,
/// and the encoding of an event between the clients.
/// </summary>
public static class LiveRouter
{
    public const ushort AllChannels = 0xFFFF;
    public const int MinNote = 0;
    public const int MaxNote = 127;
    public const byte AnySlot = 0xFF;

    private const byte NoteOffStatus = 0x80;
    private const byte NoteOnStatus = 0x90;
    private const byte ProgramChangeStatus = 0xC0;

    /// <summary>Milliseconds on the high resolution clock (QPC): the same clock for every process on the machine.</summary>
    public static double NowMs => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Only notes and program changes (guitar tone) are routed; CC, pitch bend, aftertouch, clock... are ignored.</summary>
    public static bool IsRoutable(MidiEvent midiEvent) => midiEvent is NoteOnEvent or NoteOffEvent or ProgramChangeEvent;

    public static bool AcceptsChannel(ushort channelMask, int channel) => channel is >= 0 and < 16 && (channelMask & (1 << channel)) != 0;

    public static bool AcceptsNote(LiveSlot slot, int note) => note >= slot.NoteMin && note <= slot.NoteMax;

    /// <summary>
    /// The slots of <paramref name="preset"/> that <paramref name="cid"/> plays for <paramref name="midiEvent"/>:
    /// enabled, own character, channel accepted, and for a note the note in range. A program change goes to every own slot
    /// that accepts its channel. The notes of the slots with a <see cref="LiveChordMode"/> are left out: the Host's
    /// <see cref="LiveChordEngine"/> sends them to their slot.
    /// </summary>
    public static List<LiveSlot> Route(LiveRoutingPreset preset, ulong cid, MidiEvent midiEvent)
    {
        var result = new List<LiveSlot>();
        if (preset == null || cid == 0 || !IsRoutable(midiEvent)) return result;

        foreach (var slot in preset.Slots)
        {
            if (!slot.Enabled || slot.Cid != cid) continue;

            switch (midiEvent)
            {
                case NoteEvent note:
                    if (AcceptsDirect(slot, note))
                        result.Add(slot);
                    break;
                case ProgramChangeEvent programChange:
                    if (AcceptsChannel(slot.ChannelMask, programChange.Channel))
                        result.Add(slot);
                    break;
            }
        }

        return result;
    }

    /// <summary><see cref="Route"/>, or for a packet sent to one slot, that slot when it is <paramref name="cid"/>'s.</summary>
    public static List<LiveSlot> RoutePacket(LiveRoutingPreset preset, ulong cid, MidiEvent midiEvent, byte slot)
    {
        if (slot == AnySlot) return Route(preset, cid, midiEvent);
        return cid != 0 && slot < preset.Slots.Count && preset.Slots[slot].Cid == cid ? [preset.Slots[slot]] : [];
    }

    /// <summary>The enabled slot plays this note as it arrives (channel and range accepted, no chord mode).</summary>
    public static bool AcceptsDirect(LiveSlot slot, NoteEvent note) =>
        slot.Enabled && slot.Chords == LiveChordMode.Off && AcceptsChannel(slot.ChannelMask, note.Channel) && AcceptsNote(slot, note.NoteNumber);

    /// <summary>The instrument <paramref name="cid"/> equips: its first enabled slot with an instrument, or null.</summary>
    public static uint? InstrumentFor(LiveRoutingPreset preset, ulong cid)
    {
        if (preset == null) return null;
        foreach (var slot in preset.Slots)
        {
            if (slot.Enabled && slot.Cid == cid && slot.Instrument != 0)
                return slot.Instrument;
        }
        return null;
    }

    /// <summary>Encodes a routable event; false for any other event.</summary>
    public static bool TryEncode(MidiEvent midiEvent, double timestampMs, uint sequence, out LiveMidiPacket packet)
    {
        packet = new LiveMidiPacket { TimestampMs = timestampMs, Sequence = sequence, Slot = AnySlot };
        switch (midiEvent)
        {
            case NoteOnEvent on:
                packet.Status = (byte)(NoteOnStatus | on.Channel);
                packet.Data1 = on.NoteNumber;
                packet.Data2 = on.Velocity;
                return true;
            case NoteOffEvent off:
                packet.Status = (byte)(NoteOffStatus | off.Channel);
                packet.Data1 = off.NoteNumber;
                packet.Data2 = off.Velocity;
                return true;
            case ProgramChangeEvent programChange:
                packet.Status = (byte)(ProgramChangeStatus | programChange.Channel);
                packet.Data1 = programChange.ProgramNumber;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Decodes a packet; null when the status is not a routable event.</summary>
    public static MidiEvent? Decode(in LiveMidiPacket packet)
    {
        var channel = (FourBitNumber)(packet.Status & 0x0F);
        var data1 = (SevenBitNumber)(packet.Data1 & 0x7F);
        var data2 = (SevenBitNumber)(packet.Data2 & 0x7F);
        return (packet.Status & 0xF0) switch
        {
            // velocity 0 is a note off, as SilentNoteOnPolicy.NoteOff does for the device
            NoteOnStatus when data2 == 0 => new NoteOffEvent(data1, data2) { Channel = channel },
            NoteOnStatus => new NoteOnEvent(data1, data2) { Channel = channel },
            NoteOffStatus => new NoteOffEvent(data1, data2) { Channel = channel },
            ProgramChangeStatus => new ProgramChangeEvent(data1) { Channel = channel },
            _ => null,
        };
    }

    /// <summary>
    /// Delay before playing an event the Host received at <paramref name="timestampMs"/>, so every client plays it at
    /// the same instant (<paramref name="bufferMs"/> after the Host). Clamped to [0, <paramref name="maxMs"/>];
    /// <paramref name="late"/> when that instant already passed.
    /// </summary>
    public static int ComputeDelayMs(double timestampMs, double nowMs, int bufferMs, int maxMs, out bool late)
    {
        var delay = timestampMs + Math.Max(0, bufferMs) - nowMs;
        late = delay < 0;
        if (late) return 0;
        return (int)Math.Min(Math.Round(delay), maxMs);
    }

    private static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>Note name with octave, middle C (60) = C4.</summary>
    public static string NoteName(int note) => note is < MinNote or > MaxNote ? note.ToString() : $"{NoteNames[note % 12]}{note / 12 - 1}";

    /// <summary>Channels as "All", "None" or "1, 3-5".</summary>
    public static string ChannelsLabel(ushort mask)
    {
        if (mask == AllChannels) return "All";
        if (mask == 0) return "None";

        var parts = new List<string>();
        for (var i = 0; i < 16; i++)
        {
            if (!AcceptsChannel(mask, i)) continue;
            var start = i;
            while (i + 1 < 16 && AcceptsChannel(mask, i + 1)) i++;
            parts.Add(start == i ? $"{start + 1}" : $"{start + 1}-{i + 1}");
        }
        return string.Join(", ", parts);
    }
}
