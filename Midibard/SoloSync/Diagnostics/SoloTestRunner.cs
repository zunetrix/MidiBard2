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

    private readonly BardPlayDevice _device;
    private readonly PlaybackSession _session;
    private readonly EnsembleTiming _timing;
    private readonly LiveSessionState _live;
    private readonly SoloSyncMonitor _monitor;
    private readonly IpcProvider _ipc;

    private volatile Run? _run;
    private (string Folder, double AtMs)? _pendingReport;

    private sealed class Run(SoloTestPlan plan, bool isStarter, bool plays)
    {
        public SoloTestPlan Plan { get; } = plan;
        public bool IsStarter { get; } = isStarter;
        public Queue<(double TimeMs, bool Down)> Keys { get; } = plays ? new(plan.KeyEvents()) : new();
    }

    public SoloTestRunner(BardPlayDevice device, PlaybackSession session, EnsembleTiming timing, LiveSessionState live, SoloSyncMonitor monitor, IpcProvider ipc)
    {
        _device = device;
        _session = session;
        _timing = timing;
        _live = live;
        _monitor = monitor;
        _ipc = ipc;
        _device.Ticked += OnDeviceTick;
    }

    public static string RootFolder => Path.Combine(DalamudApi.PluginInterface.ConfigDirectory.FullName, "SoloSync");

    public SoloTestPlan? Current => _run?.Plan;

    /// <summary>The last report, or why there is none.</summary>
    public string Report { get; private set; } = "";

    public string? ReportFolder { get; private set; }

    private bool IsBusy => _timing.IsRunning || _live.IsActive || _session.Current?.IsRunning == true;

    /// <summary>Starts the test on every local client. Returns why it can't start, or null.</summary>
    public string? Start(int bursts)
    {
        if (_run != null || _monitor.IsRecording)
            return "A test or a recording is already running.";
        if (IsBusy)
            return "Stop the song, the ensemble or the live input first.";

        var plan = new SoloTestPlan { Folder = NewFolder(), StartAtMs = SyncClock.NowMs + StartDelayMs, Bursts = bursts };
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

    /// <summary>Stops a recording made by hand and saves it.</summary>
    public void StopAndSave()
    {
        if (_run != null || _monitor.StopRecording() is not { } recording)
            return;
        var folder = NewFolder();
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

                var report = recordings.Count == 0 ? "No recordings in this folder." : SoloRecordingAnalyzer.Analyze(recordings).ToString();
                if (recordings.Count > 0)
                    File.WriteAllText(Path.Combine(folder, "report.txt"), report);
                Report = report;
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
        if (_run is { } run && now > run.Plan.EndAtMs + TailMs)
        {
            _run = null;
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

    private static string NewFolder() => Path.Combine(RootFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss"));

    private void Begin(SoloTestPlan plan, bool isStarter)
    {
        _monitor.StartRecording();
        _run = new Run(plan, isStarter, plays: !IsBusy);
    }

    private void CancelLocal()
    {
        if (_run == null)
            return;
        _run = null;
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

    // About every millisecond, on the ticker thread: the only reader of the run's keys
    private void OnDeviceTick()
    {
        if (_run is not { } run)
            return;

        while (run.Keys.TryPeek(out var key) && SyncClock.NowMs is var now && now >= key.TimeMs)
        {
            run.Keys.Dequeue();
            if (key.Down && now - key.TimeMs > MaxLateMs)
                continue;

            var note = (SevenBitNumber)run.Plan.MidiNote;
            NoteEvent midiEvent = key.Down ? new NoteOnEvent(note, (SevenBitNumber)100) : new NoteOffEvent(note, (SevenBitNumber)0);
            // Does nothing on a client without an instrument: that one only listens
            _device.SendEventWithMetadata(midiEvent, new BardPlayDevice.LiveInputMetaData(0));
        }
    }

    public void Dispose()
    {
        _device.Ticked -= OnDeviceTick;
        _run = null;
    }
}
