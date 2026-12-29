using MidiBard.SoloSync.Diagnostics;

namespace MidiBard.Ipc;

internal partial class IpcProvider
{
    /// <summary>Starts or cancels a solo sync test on the other local clients.</summary>
    public void SoloTest(SoloTestPlan plan)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncTest, plan.JsonSerialize()).Serialize();
        BroadCast(message);
    }
}
