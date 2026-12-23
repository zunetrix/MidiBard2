using System.Threading.Tasks;

using MidiBard.PartySync;
using MidiBard.Structs;

namespace MidiBard.Managers;

/// <summary>
/// The ensemble actions this client starts: the ready check, stopping the ensemble, and equipping or
/// unequipping every client's instrument.
/// </summary>
/// <remarks>
/// Refactor phase 3e: split from EnsembleManager, which keeps the detection side (game hooks,
/// heartbeat sync, the end-of-ensemble monitor) and raises <see cref="EnsembleManager.EnsembleStarted"/>
/// and <see cref="EnsembleManager.EnsembleEnded"/>.
/// </remarks>
[AutoConstruct]
internal sealed partial class EnsembleController
{
    private readonly Configuration _config;
    private readonly IPartySync _partySync;

    /// <summary>Begins the ready check, after <paramref name="delayMs"/> when it is positive.</summary>
    public void BeginReadyCheck(int delayMs = 0)
    {
        if (delayMs > 0)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(delayMs);
                await DalamudApi.Framework.RunOnFrameworkThread(DoBeginReadyCheck);
            });
            return;
        }

        DoBeginReadyCheck();
    }

    private unsafe void DoBeginReadyCheck()
    {
        if (AgentPerformanceMetronome.IsEnsembleModeRunning) return;

        if (AgentPerformanceMode.IsInPerformanceMode && !AgentPerformanceMetronome.Instance()->AgentInterface.IsAgentActive())
            AgentPerformanceMetronome.Instance()->AgentInterface.Show();

        Playlib.BeginReadyCheck();
        Playlib.ConfirmBeginReadyCheck();
    }

    /// <summary>Stops the running ensemble (the ready-check button, confirmed).</summary>
    public void Stop()
    {
        Playlib.BeginReadyCheck();
        Playlib.ConfirmSelectYesno();
    }

    /// <summary>
    /// Equips every client's instrument for the loaded song, then begins the ready check
    /// after <see cref="Configuration.PreReadyCheckDelayMs"/> so the instruments are out first.
    /// </summary>
    public void EquipInstrumentsAndBeginReadyCheck()
    {
        BroadcastEquipInstruments();
        BeginReadyCheck(_config.PreReadyCheckDelayMs);
    }

    /// <summary>Sends the loaded song's track setup and tells every client to equip its instrument.</summary>
    public void BroadcastEquipInstruments() => _partySync.SendTracks();

    /// <summary>Tells every client to unequip, and unequips this one.</summary>
    public void BroadcastUnequipInstruments() => _partySync.Unequip();
}
