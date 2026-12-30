using System;
using System.Globalization;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.SoloSync;
using MidiBard.SoloSync.Diagnostics;

namespace MidiBard;

/// <summary>Solo tab: the notes of this client and of the others, the sync test and its report.</summary>
internal sealed partial class NetworkDebugWidget
{
    private static readonly Vector4 SoloWarningColor = new(1f, 0.6f, 0.2f, 1f);

    private SoloSyncMonitor SoloMonitor { get; }
    private SoloTestRunner SoloTest { get; }

    private bool _soloAutoScroll = true;
    private int _soloBursts = 10;
    private SoloTestMode _soloMode;

    private static readonly (string Name, string Help)[] SoloModes =
    [
        ("Sync", "Everyone presses at the same instant."),
        ("Sync with correction", "The client that only listens measures who arrives late in each burst, and the others wait for them.\nThe first two hits of each burst stay uncorrected, to compare. Start it on the listener."),
        ("Silent events", "Looks for an event that opens the send session, or keeps it open, without a sound:\nreleasing a key that is not pressed and, on guitars, changing the tone."),
    ];
    private string? _soloTestError;

    private void DrawSoloTab()
    {
        DrawSoloMonitorRow();
        ImGui.Separator();
        DrawSoloTest();
        ImGui.Separator();

        if (SoloMonitor.Problem is { } problem)
            ImGui.TextColored(SoloWarningColor, problem);

        if (SoloTest.Report.Length > 0 && ImGui.CollapsingHeader("Report##SoloReport", ImGuiTreeNodeFlags.DefaultOpen))
            DrawSoloReport();

        DrawSoloEvents();
    }

    private void DrawSoloTest()
    {
        if (SoloTest.Current is { } plan)
        {
            var now = SyncClock.NowMs;
            ImGui.Text(now < plan.StartAtMs
                ? $"Test starts in {(plan.StartAtMs - now) / 1000:0.0} s"
                : $"Test running, {Math.Max(0, plan.EndAtMs - now) / 1000:0} s left");
            ImGui.SameLine();
            if (ImGui.Button("Cancel##SoloTestCancel"))
                SoloTest.Cancel();
            return;
        }

        ImGui.SetNextItemWidth(170 * ImGuiHelpers.GlobalScale);
        using (var combo = ImRaii.Combo("##SoloTestMode", SoloModes[(int)_soloMode].Name))
        {
            if (combo)
            {
                for (var i = 0; i < SoloModes.Length; i++)
                {
                    if (ImGui.Selectable(SoloModes[i].Name, i == (int)_soloMode))
                        _soloMode = (SoloTestMode)i;
                    ImUi.ToolTip(SoloModes[i].Help);
                }
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Run test##SoloTestStart"))
            _soloTestError = SoloTest.Start(_soloMode, _soloBursts);
        ImUi.ToolTip(
            "Every local client holding an instrument plays the same hits at the same instant, for everyone around to hear.\n" +
            "All local clients record; at the end this one makes the report.\n\n" +
            "Use at least two performers and one client without an instrument, standing 2 yalms or more apart.\n" +
            "Client sync must be on. Stop any song first.");

        if (_soloMode != SoloTestMode.Silent)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(120 * ImGuiHelpers.GlobalScale);
            ImGui.SliderInt("bursts##SoloTestBursts", ref _soloBursts, 2, 20);
        }

        ImGui.SameLine();
        var length = new SoloTestPlan { Mode = _soloMode, Bursts = _soloBursts }.EndAtMs / 1000;
        ImGui.TextDisabled($"about {length:0} s");

        if (!Config.SyncClients)
            ImGui.TextColored(SoloWarningColor, "Client sync is off: only this client would run the test.");
        if (_soloTestError != null)
            ImGui.TextColored(SoloWarningColor, _soloTestError);
    }

    private void DrawSoloMonitorRow()
    {
        var observing = SoloMonitor.Observing;
        if (ImGui.Checkbox("Monitor Solo Events##SoloObserve", ref observing))
            SoloMonitor.Observing = observing;
        ImUi.ToolTip("Keys pressed by MidiBard, solo packets sent and received, and instrument sounds started.\nOff: nothing is added to the list. Solo Sync, the test and the recordings work either way.");

        ImGui.SameLine();
        ImGui.Checkbox("Auto-scroll##SoloAutoScroll", ref _soloAutoScroll);

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Trash, "##SoloClear", "Clear the events shown"))
            SoloMonitor.ClearLiveEvents();

        ImGui.SameLine();
        using (ImRaii.Disabled(SoloTest.Current != null))
        {
            if (!SoloMonitor.IsRecording)
            {
                if (ImUi.IconButton(FontAwesomeIcon.Circle, "##SoloRecord", "Record this client only"))
                    SoloTest.Record(everyClient: false);
                ImGui.SameLine();
                if (ImGui.Button("Record all##SoloRecordAll"))
                    SoloTest.Record(everyClient: true);
                ImUi.ToolTip("Every local client records what it plays, sends and hears, one file each in the same folder.\nStop it on this client. Client sync must be on.");
            }
            else if (ImUi.IconButton(FontAwesomeIcon.Stop, "##SoloRecordStop",
                         SoloTest.IsRecordingAll ? "Stop and save the recording of every client" : "Stop and save the recording of this client"))
            {
                SoloTest.StopAndSave();
            }
        }

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##SoloFolder", "Open the recordings folder"))
        {
            var folder = SoloTest.ReportFolder ?? SoloTestRunner.RootFolder;
            System.IO.Directory.CreateDirectory(folder);
            WindowsApi.OpenFolder(folder);
        }

        if (SoloTest.ReportFolder is { } last)
        {
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Sync, "##SoloAnalyze",
                    "Make the report again\nRecordings of other computers can be copied to the folder first"))
                SoloTest.Analyze(last);
        }

        if (SoloMonitor.IsRecording)
        {
            ImGui.SameLine();
            ImGui.TextColored(SoloWarningColor, $"Recording{(SoloTest.IsRecordingAll ? " all clients" : "")}: {SoloMonitor.RecordedCount} events");
        }

        if (SoloMonitor.Observing && SoloMonitor.Grid.GetBoundaryMs((long)SyncClock.NowMs) is { } boundary)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"Slot phase {SoloGridTracker.SlotPhase(boundary, 0)} ms, send session {SoloMonitor.Grid.SessionId}");
        }
    }

    private void DrawSoloReport()
    {
        if (ImUi.IconButton(FontAwesomeIcon.Copy, "##SoloReportCopy", "Copy the report"))
            ImGui.SetClipboardText(SoloTest.Report);

        using var child = ImRaii.Child("##SoloReportText", new Vector2(-1, 260 * ImGuiHelpers.GlobalScale), true, ImGuiWindowFlags.HorizontalScrollbar);
        if (child)
            ImGui.Text(SoloTest.Report);
    }

    private void DrawSoloEvents()
    {
        var events = SoloMonitor.GetLiveEvents();
        if (events.Count == 0)
        {
            ImGui.TextDisabled(SoloMonitor.Observing ? "Waiting for solo notes..." : "Enable monitoring to see the notes as they happen.");
            return;
        }

        using var table = ImRaii.Table("##SoloEvents", 5,
            ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoSavedSettings,
            new Vector2(-1, Math.Max(200 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().Y)));
        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Time (ms)", ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Event", ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Performer", ImGuiTableColumnFlags.WidthFixed, 130 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Since last", ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Notes", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        var lastTimes = new System.Collections.Generic.Dictionary<(SoloEventKind, uint), double>();
        foreach (var e in events)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Text((e.TimeMs % 1_000_000).ToString("0.0", CultureInfo.InvariantCulture));

            ImGui.TableNextColumn();
            ImGui.Text(e.Kind.ToString());

            ImGui.TableNextColumn();
            ImGui.Text(e.Kind == SoloEventKind.Sound ? $"{e.X:0.0}, {e.Z:0.0}" : ResolveSourceName(e.Source));

            ImGui.TableNextColumn();
            if (lastTimes.TryGetValue((e.Kind, e.Source), out var last))
                ImGui.Text((e.TimeMs - last).ToString("0.0", CultureInfo.InvariantCulture));
            lastTimes[(e.Kind, e.Source)] = e.TimeMs;

            ImGui.TableNextColumn();
            if (e.Notes.Length > 0)
                DrawNoteBar(e.Notes, e.Tones);
            else
                ImGui.Text(e.Kind switch
                {
                    SoloEventKind.Sound => $"{e.Text.Split('/').Last()}  note {e.Key}",
                    SoloEventKind.Probe => e.Text,
                    SoloEventKind.Delay => $"{e.Key} ms",
                    _ => $"key {e.Key}",
                });
        }

        if (_soloAutoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 4)
            ImGui.SetScrollHereY(1f);
    }
}
