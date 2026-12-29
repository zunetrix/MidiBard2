using MidiBard.SoloSync;
using MidiBard.SoloSync.Diagnostics;

namespace MidiBard.Ipc;

internal partial class IpcProvider
{
    /// <summary>A message of a Solo Sync session.</summary>
    public void SoloSync(SoloMessage solo)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncMessage, solo.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>Starts or cancels a solo sync test on the other local clients.</summary>
    public void SoloTest(SoloTestPlan plan)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncTest, plan.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>Tells the performers of the test how long to wait in this burst.</summary>
    public void SoloTestDelays(SoloTestDelays delays)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncTestDelays, delays.JsonSerialize()).Serialize();
        BroadCast(message);
    }
}
