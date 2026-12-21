using MidiBard.LiveInput;

namespace MidiBard.Ipc;

/// <summary>Applies the live input messages: the Host's events, its session, and panic.</summary>
[AutoConstruct]
internal sealed partial class LiveInputIpcHandler : IIpcHandler
{
    private readonly LiveInputService _live;

    [IpcHandle(IpcMessageType.MidiEvent)]
    private void HandleMidiEvent(IpcMessage message) => _live.HandleRemotePacket(message.DataStruct<LiveMidiPacket>());

    [IpcHandle(IpcMessageType.LiveSession)]
    private void HandleLiveSession(IpcMessage message)
    {
        var session = message.StringData[0].JsonDeserialize<LiveSessionInfo>();
        if (session != null)
            _live.ApplyRemoteSession(session);
    }

    [IpcHandle(IpcMessageType.LiveEquip)]
    private void HandleLiveEquip(IpcMessage message)
    {
        var preset = message.StringData[0].JsonDeserialize<LiveRoutingPreset>();
        if (preset != null)
            _live.EquipLocal(preset);
    }

    [IpcHandle(IpcMessageType.LivePresets)]
    private void HandleLivePresets(IpcMessage message)
    {
        var presets = message.StringData[0].JsonDeserialize<LivePresetsInfo>();
        if (presets != null)
            _live.ApplyRemotePresets(presets);
    }

    [IpcHandle(IpcMessageType.LivePanic)]
    private void HandleLivePanic(IpcMessage message) => _live.PanicLocal();
}
