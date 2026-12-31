using MidiBard.BardSync;
using MidiBard.BardSync.Diagnostics;

namespace MidiBard.Ipc;

internal partial class IpcProvider
{
    /// <summary>A message of a Bard Sync session.</summary>
    public void BardSync(SyncMessage sync)
    {
        var message = IpcMessage.Create(IpcMessageType.BardSyncMessage, sync.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>The other local clients connect to a Bard Sync host of another computer; empty = disconnect.</summary>
    public void BardSyncLink(string invite)
    {
        var message = IpcMessage.Create(IpcMessageType.BardSyncLink, invite).Serialize();
        BroadCast(message);
    }

    /// <summary>
    /// Where songs of other computers go and whether they are accepted: every local client looks for them there. Not with
    /// <see cref="SyncAllSettings"/>, which only a party leader sends.
    /// </summary>
    public void BardSyncSongSettings(string folder, bool receive)
    {
        var message = IpcMessage.Create(IpcMessageType.BardSyncSongSettings, folder, receive.ToString()).Serialize();
        BroadCast(message);
    }

    /// <summary>Starts or cancels a Bard Sync test on the other local clients.</summary>
    public void SyncTest(SyncTestPlan plan)
    {
        var message = IpcMessage.Create(IpcMessageType.BardSyncTest, plan.JsonSerialize()).Serialize();
        BroadCast(message);
    }

    /// <summary>The other local clients record what they see into this folder; empty = stop and save.</summary>
    public void SyncRecord(string folder)
    {
        var message = IpcMessage.Create(IpcMessageType.BardSyncRecord, folder).Serialize();
        BroadCast(message);
    }

    /// <summary>Tells the performers of the test how long to wait in this burst.</summary>
    public void SyncTestDelays(SyncTestDelays delays)
    {
        var message = IpcMessage.Create(IpcMessageType.BardSyncTestDelays, delays.JsonSerialize()).Serialize();
        BroadCast(message);
    }
}
