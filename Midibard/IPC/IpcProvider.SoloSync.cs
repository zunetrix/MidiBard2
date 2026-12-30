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

    /// <summary>The other local clients connect to a Solo Sync host of another computer; empty = disconnect.</summary>
    public void SoloSyncLink(string invite)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncLink, invite).Serialize();
        BroadCast(message);
    }

    /// <summary>
    /// Where songs of other computers go and whether they are accepted: every local client looks for them there. Not with
    /// <see cref="SyncAllSettings"/>, which only a party leader sends.
    /// </summary>
    public void SoloSyncSongSettings(string folder, bool receive)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncSongSettings, folder, receive.ToString()).Serialize();
        BroadCast(message);
    }

    /// <summary>Starts or cancels a solo sync test on the other local clients.</summary>
    public void SoloTest(SoloTestPlan plan)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncTest, plan.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>The other local clients record what they see into this folder; empty = stop and save.</summary>
    public void SoloRecord(string folder)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncRecord, folder).Serialize();
        BroadCast(message);
    }

    /// <summary>Tells the performers of the test how long to wait in this burst.</summary>
    public void SoloTestDelays(SoloTestDelays delays)
    {
        var message = IpcMessage.Create(IpcMessageType.SoloSyncTestDelays, delays.JsonSerialize()).Serialize();
        BroadCast(message);
    }
}
