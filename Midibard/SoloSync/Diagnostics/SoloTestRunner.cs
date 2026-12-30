using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Plugin.Services;

using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;

using MidiBard.Control;
using MidiBard.Control.MidiControl;
using MidiBard.Ipc;
using MidiBard.LiveInput;
using MidiBard.Managers;
using MidiBard.Structs;

namespace MidiBard.SoloSync.Diagnostics;

/// <summary>
/// Runs a <see cref="SoloTestPlan"/> on every local client: those holding an instrument play it, all of them record.
/// The client that started it reads the recordings and makes the report.
/// </summary>
internal sealed class SoloTestRunner : IFrameworkTickable, IDisposable
{
    private const double StartDelayMs = 3000;

    /// <summary>Recording goes on after the last hit: its packet leaves and arrives later.</summary>
    private const double TailMs = 3000;

    /// <summary>Time the other clients have to save their files.</summary>
    private const double SaveWaitMs = 2000;

    /// <summary>A hit this late (the game froze) is skipped, so it does not disturb the next ones.</summary>
    private const double MaxLateMs = 100;

    /// <summary>Wait after the first arrival of a burst for the late ones (400 ms was seen), before sending the delays.</summary>
    private const double AnchorWaitMs = 550;

    private const int ProbeKey = 12;
    private const int GuitarToneCount = 5;

    private readonly BardPlayDevice _device;
    private readonly PlaybackSession _session;
    private readonly EnsembleTiming _timing;
    private readonly LiveSessionState _live;
    private readonly SoloSyncMonitor _monitor;
    private readonly SoloSyncState _solo;
    private readonly IpcProvider _ipc;

    private readonly SoloAnchorTracker _anchors = new();
    private volatile Run? _run;
    private (string Folder, double AtMs)? _pendingReport;
    private string? _recordFolder;

    private sealed class Run(SoloTestPlan plan, bool isStarter, bool plays)
    {
        public SoloTestPlan Plan { get; } = plan;
        public bool IsStarter { get; } = isStarter;
        public Queue<SoloTestAction> Actions { get; } = plays ? new(plan.Actions()) : new();

        /// <summary>Last burst whose delays the listener sent.</summary>
        public int SentBurst { get; set; } = -1;

        /// <summary>This performer's delay, and the burst it is for.</summary>
        public (int Burst, int Ms) Delay { get; set; } = (-1, 0);

        public int? OriginalTone { get; set; }
    }

    public SoloTestRunner(BardPlayDevice device, PlaybackSession session, EnsembleTiming timing, LiveSessionState live, SoloSyncMonitor monitor, SoloSyncState solo, IpcProvider ipc)
    {
        _device = device;
        _session = session;
        _timing = timing;
        _live = live;
        _monitor = monitor;
        _solo = solo;
        _ipc = ipc;
        _device.Ticked += OnDeviceTick;
        _monitor.PacketReceived += _anchors.Observe;
    }

    public static string RootFolder => Path.Combine(DalamudApi.PluginInterface.ConfigDirectory.FullName, "SoloSync");

    public SoloTestPlan? Current => _run?.Plan;

    /// <summary>The last report, or why there is none.</summary>
    public string Report { get; private set; } = "";

    public string? ReportFolder { get; private set; }

    private bool IsBusy => _timing.IsRunning || _live.IsActive || _solo.IsActive || _session.Current?.IsRunning == true;

    /// <summary>Starts the test on every local client. Returns why it can't start, or null.</summary>
    public string? Start(SoloTestMode mode, int bursts)
    {
        if (_run != null || _monitor.IsRecording)
            return "A test or a recording is already running.";
        if (IsBusy)
            return "Stop the song, the ensemble, the live input or the solo sync session first.";
        if (mode == SoloTestMode.Anchor && AgentPerformanceMode.IsInPerformanceMode)
            return "Start this test on the client that only listens: it measures the others.";

        var plan = new SoloTestPlan { Mode = mode, Folder = NewFolder(), StartAtMs = SyncClock.NowMs + StartDelayMs, Bursts = bursts };
        Report = "";
        ReportFolder = null;
        _pendingReport = null;
        _ipc.SoloTest(plan);
        Begin(plan, isStarter: true);
        return null;
    }

    /// <summary>Stops the test on every local client, keeping nothing.</summary>
    public void Cancel()
    {
        _ipc.SoloTest(new SoloTestPlan { Cancel = true });
        CancelLocal();
    }

    /// <summary>A plan sent by another local client.</summary>
    public void ApplyRemote(SoloTestPlan plan)
    {
        if (plan.Cancel)
        {
            CancelLocal();
            return;
        }

        // Sent about StartDelayMs before the start; anything else is stale
        var wait = plan.StartAtMs - SyncClock.NowMs;
        if (_run != null || _monitor.IsRecording || wait is < 0 or > StartDelayMs)
        {
            DalamudApi.PluginLog.Warning($"[SoloSync] test ignored (busy, or it starts in {wait:0} ms)");
            return;
        }

        Begin(plan, isStarter: false);
    }

    /// <summary>The listener measured a burst: this client waits as long as it says.</summary>
    public void ApplyRemoteDelays(SoloTestDelays delays)
    {
        if (_run is not { } run || run.Plan.Folder != delays.Folder || !delays.DelaysMs.TryGetValue(_monitor.LocalEntityId, out var ms))
            return;

        ms = Math.Clamp(ms, 0, SoloAnchorTracker.MaxDelayMs);
        lock (run)
            run.Delay = (delays.Burst, ms);
        _monitor.Note(SoloEventKind.Delay, ms);
    }

    /// <summary>Records what this client sees, or every local client, until <see cref="StopAndSave"/>.</summary>
    public void Record(bool everyClient)
    {
        var folder = NewFolder();
        if (!BeginRecord(folder) || !everyClient)
            return;
        IsRecordingAll = true;
        _ipc.SoloRecord(folder);
    }

    /// <summary>This client started a recording on every local client.</summary>
    public bool IsRecordingAll { get; private set; }

    /// <summary>Another local client started (a folder) or stopped (empty) a recording on all of them.</summary>
    public void ApplyRemoteRecord(string folder)
    {
        if (folder.Length == 0)
            SaveRecord();
        else if (!BeginRecord(folder))
            DalamudApi.PluginLog.Warning("[SoloSync] recording ignored: a test or a recording is already running");
    }

    /// <summary>Stops a recording made by hand and saves it, one file per client in the same folder.</summary>
    public void StopAndSave()
    {
        if (IsRecordingAll)
            _ipc.SoloRecord("");
        SaveRecord();
    }

    private bool BeginRecord(string folder)
    {
        if (_run != null || _monitor.IsRecording)
            return false;
        _recordFolder = folder;
        _monitor.StartRecording();
        return true;
    }

    private void SaveRecord()
    {
        IsRecordingAll = false;
        if (_run != null || _recordFolder is not { } folder)
            return;
        _recordFolder = null;
        if (_monitor.StopRecording() is not { } recording)
            return;
        Save(recording, folder);
        ReportFolder = folder;
    }

    /// <summary>Reads every recording of <paramref name="folder"/> in the background and makes the report.</summary>
    public void Analyze(string folder)
    {
        ReportFolder = folder;
        Report = "Reading the recordings...";
        Task.Run(() =>
        {
            try
            {
                var recordings = new List<SoloRecording>();
                foreach (var file in Directory.EnumerateFiles(folder, "*" + SoloRecordingFile.Extension).Order())
                {
                    using var reader = new StreamReader(file);
                    recordings.Add(SoloRecordingFile.Read(reader));
                }

                if (recordings.Count == 0)
                {
                    Report = "No recordings in this folder.";
                    return;
                }

                var report = SoloRecordingAnalyzer.Analyze(recordings);
                File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
                File.WriteAllText(Path.Combine(folder, "report-details.txt"), report.ToDetailedString());
                Report = report.ToString();
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Error(e, "[SoloSync] could not make the report");
                Report = $"Could not make the report: {e.Message}";
            }
        });
    }

    public void Tick(IFramework framework)
    {
        var now = SyncClock.NowMs;
        if (_run is { IsStarter: true, Plan.Mode: SoloTestMode.Anchor } anchored)
            SendDelays(anchored, now);

        if (_run is { } run && now > run.Plan.EndAtMs + TailMs)
        {
            _run = null;
            RestoreTone(run);
            if (_monitor.StopRecording() is { } recording)
                Save(recording, run.Plan.Folder);
            if (run.IsStarter)
                _pendingReport = (run.Plan.Folder, now + SaveWaitMs);
        }

        if (_pendingReport is { } pending && now > pending.AtMs)
        {
            _pendingReport = null;
            Analyze(pending.Folder);
        }
    }

    // Once per burst, when the late performers had time to arrive
    private void SendDelays(Run run, double now)
    {
        var (burst, startMs) = run.Plan.BurstAt(now);
        if (burst < 0 || burst >= run.Plan.Bursts || burst == run.SentBurst)
            return;
        if (_anchors.FirstArrivalSince(startMs) is not { } first || now < first + AnchorWaitMs)
            return;

        run.SentBurst = burst;
        _ipc.SoloTestDelays(new SoloTestDelays { Folder = run.Plan.Folder, Burst = burst, DelaysMs = _anchors.GetDelays(startMs) });
    }

    private static string NewFolder() => Path.Combine(RootFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss"));

    private void Begin(SoloTestPlan plan, bool isStarter)
    {
        _anchors.Reset();
        _monitor.StartRecording();
        _run = new Run(plan, isStarter, plays: !IsBusy);
    }

    private void CancelLocal()
    {
        if (_run is not { } run)
            return;
        _run = null;
        RestoreTone(run);
        _monitor.StopRecording();
        _device.ReleaseHeldKey();
    }

    private static void Save(SoloRecording recording, string folder) => Task.Run(() =>
    {
        try
        {
            SoloSyncMonitor.Save(recording, folder);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SoloSync] could not save the recording");
        }
    });

    // About every millisecond, on the ticker thread: the only reader of the run's actions
    private void OnDeviceTick()
    {
        if (_run is not { } run)
            return;

        while (run.Actions.TryPeek(out var action))
        {
            var now = SyncClock.NowMs;
            var late = now - DueTime(run, action, now);
            if (late < 0)
                return;

            run.Actions.Dequeue();
            if (late <= MaxLateMs || action.Kind == SoloTestActionKind.KeyUp)
                Do(run, action);
        }
    }

    private double DueTime(Run run, SoloTestAction action, double now)
    {
        if (run.Plan.Mode != SoloTestMode.Anchor || action.Hit < SoloTestPlan.FirstCorrectedHit)
            return action.TimeMs;

        int delay;
        lock (run)
        {
            if (run.Delay.Burst != action.Burst)
                return action.TimeMs;
            delay = run.Delay.Ms;
        }

        if (_monitor.Grid.GetSessionStartMs(now) is not { } sessionStart)
            return action.TimeMs + delay;

        // The release moves with its key press
        var held = action.Kind == SoloTestActionKind.KeyUp ? SoloTestPlan.HoldMs : 0;
        var partStart = run.Plan.StartAtMs + action.Burst * run.Plan.BurstPeriodMs;
        return SoloAnchorTracker.GetPressTime(action.TimeMs - held, partStart, sessionStart, delay) + held;
    }

    private void Do(Run run, SoloTestAction action)
    {
        if (action.Kind == SoloTestActionKind.Probe)
        {
            if (AgentPerformanceMode.IsInPerformanceMode && TryProbe(run, action.Probe))
                _monitor.Note(SoloEventKind.Probe, (int)action.Goal, action.Probe.ToString());
            return;
        }

        var note = (SevenBitNumber)run.Plan.MidiNote;
        NoteEvent midiEvent = action.Kind == SoloTestActionKind.KeyDown
            ? new NoteOnEvent(note, (SevenBitNumber)100)
            : new NoteOffEvent(note, (SevenBitNumber)0);
        // Does nothing on a client without an instrument: that one only listens
        _device.SendEventWithMetadata(midiEvent, new BardPlayDevice.LiveInputMetaData(0));
    }

    /// <summary>False when this client can't try it.</summary>
    private static bool TryProbe(Run run, SoloProbe probe)
    {
        switch (probe)
        {
            case SoloProbe.None:
                return true;
            case SoloProbe.Release:
                return Playlib.ReleaseKey(ProbeKey);
            case SoloProbe.GuitarTone when PerformanceState.PlayingGuitar:
                var tone = AgentPerformanceMode.CurrentGroupTone;
                run.OriginalTone ??= tone;
                return Playlib.GuitarSwitchTone(tone == run.OriginalTone ? (tone + 1) % GuitarToneCount : run.OriginalTone.Value);
            default:
                return false;
        }
    }

    private static void RestoreTone(Run run)
    {
        if (run.OriginalTone is { } tone && AgentPerformanceMode.IsInPerformanceMode && PerformanceState.PlayingGuitar)
            Playlib.GuitarSwitchTone(tone);
    }

    public void Dispose()
    {
        _device.Ticked -= OnDeviceTick;
        _monitor.PacketReceived -= _anchors.Observe;
        _run = null;
    }
}
