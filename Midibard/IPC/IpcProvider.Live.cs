using MidiBard.LiveInput;

namespace MidiBard.Ipc;

internal partial class IpcProvider
{
    /// <summary>Sends a live event to the other local clients (the Host plays its own part directly).</summary>
    public void LiveMidiEvent(LiveMidiPacket packet)
    {
        var message = IpcMessage.Create(IpcMessageType.MidiEvent, packet).Serialize();
        BroadCast(message);
    }

    /// <summary>Starts, updates or stops the live session on the other local clients.</summary>
    public void LiveSession(LiveSessionInfo session)
    {
        var message = IpcMessage.Create(IpcMessageType.LiveSession, session.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>
    /// Every other local client puts its instrument away, in a party or not, like <see cref="LiveEquip"/>
    /// (<see cref="UpdateInstrument"/> is sent by the party leader only).
    /// </summary>
    public void LiveUnequip()
    {
        var message = IpcMessage.Create(IpcMessageType.SetInstrument, false).Serialize();
        BroadCast(message);
    }

    /// <summary>Every local client equips the instrument of its slot in <paramref name="preset"/> (no session needed).</summary>
    public void LiveEquip(LiveRoutingPreset preset)
    {
        var message = IpcMessage.Create(IpcMessageType.LiveEquip, preset.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>Sends the routing presets to the other local clients (their copy in memory, saved by the sender).</summary>
    public void LivePresets(LivePresetsInfo presets)
    {
        var message = IpcMessage.Create(IpcMessageType.LivePresets, presets.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>Every local client releases its key and drops the live events it still waits to play.</summary>
    public void LivePanic()
    {
        var message = IpcMessage.Create(IpcMessageType.LivePanic, true).Serialize();
        BroadCast(message);
    }
}
