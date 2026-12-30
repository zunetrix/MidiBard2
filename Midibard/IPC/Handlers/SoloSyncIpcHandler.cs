using MidiBard.SoloSync;
using MidiBard.SoloSync.Diagnostics;
using MidiBard.SoloSync.Link;

namespace MidiBard.Ipc;

/// <summary>Applies the solo sync messages of the other local clients.</summary>
[AutoConstruct]
internal sealed partial class SoloSyncIpcHandler : IIpcHandler
{
    private readonly SoloTestRunner _runner;
    private readonly SoloNetwork _network;
    private readonly Configuration _config;

    [IpcHandle(IpcMessageType.SoloSyncMessage)]
    private void HandleSoloSync(IpcMessage message)
    {
        var solo = message.StringData[0].JsonDeserialize<SoloMessage>();
        if (solo != null)
            _network.ReceiveLocal(solo);
    }

    [IpcHandle(IpcMessageType.SoloSyncLink)]
    private void HandleSoloLink(IpcMessage message)
    {
        var invite = message.StringData[0];
        DalamudApi.Framework.RunOnFrameworkThread(() =>
        {
            if (invite.Length == 0)
                _network.Disconnect();
            else if (_network.Follow(invite) is { } problem)
                DalamudApi.PluginLog.Warning($"[SoloSync] could not connect: {problem}");
        });
    }

    // Not saved here: the sender saved it, and the clients of a computer may share the file
    [IpcHandle(IpcMessageType.SoloSyncSongSettings)]
    private void HandleSoloSongSettings(IpcMessage message)
    {
        _config.SoloSyncSongFolder = message.StringData[0];
        _config.SoloSyncReceiveSongs = bool.TryParse(message.StringData[1], out var receive) && receive;
    }

    [IpcHandle(IpcMessageType.SoloSyncTest)]
    private void HandleSoloTest(IpcMessage message)
    {
        var plan = message.StringData[0].JsonDeserialize<SoloTestPlan>();
        if (plan != null)
            _runner.ApplyRemote(plan);
    }

    [IpcHandle(IpcMessageType.SoloSyncRecord)]
    private void HandleSoloRecord(IpcMessage message)
    {
        var folder = message.StringData[0];
        DalamudApi.Framework.RunOnFrameworkThread(() => _runner.ApplyRemoteRecord(folder));
    }

    [IpcHandle(IpcMessageType.SoloSyncTestDelays)]
    private void HandleSoloTestDelays(IpcMessage message)
    {
        var delays = message.StringData[0].JsonDeserialize<SoloTestDelays>();
        if (delays != null)
            _runner.ApplyRemoteDelays(delays);
    }
}
