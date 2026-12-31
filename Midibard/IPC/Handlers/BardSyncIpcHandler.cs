using MidiBard.BardSync;
using MidiBard.BardSync.Diagnostics;
using MidiBard.BardSync.Link;

namespace MidiBard.Ipc;

/// <summary>Applies the Bard Sync messages of the other local clients.</summary>
[AutoConstruct]
internal sealed partial class BardSyncIpcHandler : IIpcHandler
{
    private readonly SyncTestRunner _runner;
    private readonly SyncNetwork _network;
    private readonly Configuration _config;

    [IpcHandle(IpcMessageType.BardSyncMessage)]
    private void HandleBardSync(IpcMessage message)
    {
        var sync = message.StringData[0].JsonDeserialize<SyncMessage>();
        if (sync != null)
            _network.ReceiveLocal(sync);
    }

    [IpcHandle(IpcMessageType.BardSyncLink)]
    private void HandleSyncLink(IpcMessage message)
    {
        var invite = message.StringData[0];
        DalamudApi.Framework.RunOnFrameworkThread(() =>
        {
            if (invite.Length == 0)
                _network.Disconnect();
            else if (_network.Follow(invite) is { } problem)
                DalamudApi.PluginLog.Warning($"[BardSync] could not connect: {problem}");
        });
    }

    // Not saved here: the sender saved it, and the clients of a computer may share the file
    [IpcHandle(IpcMessageType.BardSyncSongSettings)]
    private void HandleSyncSongSettings(IpcMessage message)
    {
        _config.BardSyncSongFolder = message.StringData[0];
        _config.BardSyncReceiveSongs = bool.TryParse(message.StringData[1], out var receive) && receive;
    }

    [IpcHandle(IpcMessageType.BardSyncTest)]
    private void HandleSyncTest(IpcMessage message)
    {
        var plan = message.StringData[0].JsonDeserialize<SyncTestPlan>();
        if (plan != null)
            _runner.ApplyRemote(plan);
    }

    [IpcHandle(IpcMessageType.BardSyncRecord)]
    private void HandleSyncRecord(IpcMessage message)
    {
        var folder = message.StringData[0];
        DalamudApi.Framework.RunOnFrameworkThread(() => _runner.ApplyRemoteRecord(folder));
    }

    [IpcHandle(IpcMessageType.BardSyncTestDelays)]
    private void HandleSyncTestDelays(IpcMessage message)
    {
        var delays = message.StringData[0].JsonDeserialize<SyncTestDelays>();
        if (delays != null)
            _runner.ApplyRemoteDelays(delays);
    }
}
