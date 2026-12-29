using MidiBard.SoloSync;
using MidiBard.SoloSync.Diagnostics;

namespace MidiBard.Ipc;

/// <summary>Applies the solo sync messages of the other local clients.</summary>
[AutoConstruct]
internal sealed partial class SoloSyncIpcHandler : IIpcHandler
{
    private readonly SoloTestRunner _runner;
    private readonly SoloSyncService _service;

    [IpcHandle(IpcMessageType.SoloSyncMessage)]
    private void HandleSoloSync(IpcMessage message)
    {
        var solo = message.StringData[0].JsonDeserialize<SoloMessage>();
        if (solo != null)
            _service.Receive(solo);
    }

    [IpcHandle(IpcMessageType.SoloSyncTest)]
    private void HandleSoloTest(IpcMessage message)
    {
        var plan = message.StringData[0].JsonDeserialize<SoloTestPlan>();
        if (plan != null)
            _runner.ApplyRemote(plan);
    }

    [IpcHandle(IpcMessageType.SoloSyncTestDelays)]
    private void HandleSoloTestDelays(IpcMessage message)
    {
        var delays = message.StringData[0].JsonDeserialize<SoloTestDelays>();
        if (delays != null)
            _runner.ApplyRemoteDelays(delays);
    }
}
