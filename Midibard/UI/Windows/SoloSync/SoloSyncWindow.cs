using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using MidiBard.Control.MidiControl;
using MidiBard.Ipc;
using MidiBard.RemoteControl;
using MidiBard.SoloSync;
using MidiBard.SoloSync.Link;

namespace MidiBard;

/// <summary>Solo Sync: the song, who plays each track, and what each bard is doing (<see cref="SoloSyncService"/>).</summary>
internal sealed partial class SoloSyncWindow : ThemedWindow
{
    private const ImGuiTableFlags TableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;

    private readonly Configuration _config;
    private readonly SoloSyncService _solo;
    private readonly PlaybackSession _playback;
    private readonly SoloNetwork _network;
    private readonly SoloLinkHost _host;
    private readonly RemoteControlHost _remoteControl;
    private readonly TunnelHost _tunnel;
    private readonly WindowManager _windows;
    private readonly IpcProvider _ipc;
    private readonly FileDialogService _fileDialog;

    private volatile string? _error;
    private readonly SoloReadiness _readiness = new();
    private bool _opening;
    private bool _hadSession;
    private bool _computersOpen = true;

    public SoloSyncWindow(
        Configuration config, SoloSyncService solo, PlaybackSession playback, SoloNetwork network, SoloLinkHost host,
        RemoteControlHost remoteControl, TunnelHost tunnel, WindowManager windows, IpcProvider ipc, FileDialogService fileDialog)
        : base($"{Plugin.Name} Solo Sync###SoloSyncWindow")
    {
        _config = config;
        _solo = solo;
        _playback = playback;
        _network = network;
        _host = host;
        _remoteControl = remoteControl;
        _tunnel = tunnel;
        _windows = windows;
        _ipc = ipc;
        _fileDialog = fileDialog;

        Size = ImGuiHelpers.ScaledVector2(620, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = ImGuiHelpers.ScaledVector2(480, 320) };
    }

    public override void Draw()
    {
        if (!_config.SyncClients && _network.Link == null)
            ImGui.TextColored(Style.Colors.Yellow, "Client sync is off: the other clients of this computer would not play.");
        if (_solo.MonitorProblem is { } problem)
            ImGui.TextColored(Style.Colors.Yellow, $"{problem}. Bards may sound up to 0.4 s apart.");

        DrawSong();
        var session = _solo.Session;
        var cast = session == null ? [] : GetCast(session);
        if (session != null)
        {
            ImGui.Spacing();
            _readiness.Update(Environment.TickCount64, cast.Select(cid => (cid, _solo.Bards.GetValueOrDefault(cid))).ToList());
            DrawTransport(session);
            DrawReadiness(session);
        }
        ImGui.Separator();

        // Before a session the other computers are what is left to set up; during one, the tracks matter more
        if (_hadSession != (session != null))
        {
            _hadSession = session != null;
            _computersOpen = !_hadSession;
            _readiness.Clear();
        }

        // The song and the player stay in sight, the rest scrolls
        using var content = ImRaii.Child("##SoloContent");
        if (!content)
            return;

        if (session == null)
        {
            ImGui.TextWrapped(_network.Link == null
                ? "Every client plays its own track of the song, solo, no party needed. Open a song to start a session."
                : "Waiting for the host to open a song.");
        }
        else
        {
            DrawTracks(session);
            ImGui.Spacing();
            DrawBards(session, cast);
            ImGui.Spacing();
            DrawOptions(session);
        }
        ImGui.Spacing();
        DrawComputers();
    }

    private void DrawSong()
    {
        if (_solo.Session is { } session)
        {
            ImUi.TextIcon(FontAwesomeIcon.Music, _config.themeColor);
            ImGui.SameLine();
            ImGui.Text(Path.GetFileNameWithoutExtension(session.FilePath));
            ImUi.ToolTip(Path.GetFileName(session.FilePath));
            if (!_solo.IsHost)
            {
                ImGui.SameLine();
                ImUi.TextMuted($"(hosted by {NameOf(session.HostCid)})");
            }
        }
        else
        {
            using (ImRaii.Disabled(_network.Link != null))
            {
                if (ImGui.Button("Open a MIDI file...##SoloOpen"))
                    PickFile();
                ImGui.SameLine();
                var loaded = _playback.Current?.FilePath;
                using (ImRaii.Disabled(string.IsNullOrEmpty(loaded)))
                {
                    if (ImGui.Button("Use the loaded song##SoloUseLoaded"))
                        Open(loaded!);
                }
                ImUi.ToolTip(GetLoadedSongTooltip(loaded));
            }
        }

        if (_error is { } error)
            ImGui.TextColored(Style.Colors.Red, error);
    }

    private void PickFile() => _fileDialog.FileDialogManager.OpenFileDialog(
        title: "Solo Sync: MIDI file",
        filters: "MIDI{.mid,.midi}",
        selectionCountMax: 1,
        callback: (result, paths) =>
        {
            if (result && paths.Count > 0)
                Open(paths[0]);
        });

    private static string GetLoadedSongTooltip(string? loaded) => string.IsNullOrEmpty(loaded)
        ? "Load a song in the main window first. Songs of the online library need to be saved to a file."
        : $"Use the song loaded in the main window: {Path.GetFileNameWithoutExtension(loaded)}";

    private void Open(string filePath)
    {
        // Not by disabling the buttons: a file opens in an instant, and they would blink
        if (_opening)
            return;
        _error = null;
        _opening = true;
        _ = OpenAsync(filePath);
    }

    private async Task OpenAsync(string filePath)
    {
        try
        {
            _error = await _solo.HostAsync(filePath);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SoloSync] could not open the song");
            _error = e.Message;
        }
        finally
        {
            _opening = false;
        }
    }

    private void DrawTransport(SoloSession session)
    {
        DrawPosition();

        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, ImGuiHelpers.ScaledVector2(4, 4)))
        {
            using (ImRaii.Disabled(!_solo.IsHost))
                DrawPlayButtons(session);
            ImGui.SameLine(0, GroupGap);
            using (ImRaii.Disabled(!_solo.CanEdit))
            {
                DrawSongButtons(session);
                ImGui.SameLine(0, GroupGap);
                DrawInstrumentButtons();
            }
            ImGui.SameLine(0, GroupGap);
            if (ImUi.IconButtonStyled(FontAwesomeIcon.SignOutAlt, ImUiTone.Default, "##SoloLeave",
                    _solo.IsHost ? "End the session on every client" : "Leave the session on this client", Style.Dimensions.ButtonLarge))
                _solo.Leave();
        }
        ImUi.HelpMarker("Listen from a client that is not playing: a bard hears its own notes almost 2 s before the others'.");
    }

    private static float GroupGap => 14 * ImGuiHelpers.GlobalScale;

    private void DrawPosition()
    {
        using var disabled = ImRaii.Disabled(!_solo.IsHost);
        var position = TimeSpan.FromMilliseconds(Math.Max(0, _solo.PositionMs));
        if (_solo.Score is not { } score)
        {
            ImGui.Text(ImUi.FormatPlaybackTime(position));
            return;
        }

        if (ImUi.SeekBar("SoloSeek", position, TimeSpan.FromMilliseconds(score.DurationMs), out var seekTo))
            _seekTo = seekTo;
        // Each move restarts every client: only the last one counts
        if (_seekTo is { } target && !ImGui.IsItemActive())
        {
            _seekTo = null;
            _solo.Seek(target.TotalMilliseconds);
        }
    }

    private void DrawPlayButtons(SoloSession session)
    {
        var size = Style.Dimensions.ButtonLarge;
        if (session.State == SoloPlayState.Playing)
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Pause, ImUiTone.Success, "##SoloPause", "Pause", size))
                _solo.Pause();
        }
        else if (ImUi.IconButtonStyled(FontAwesomeIcon.Play, _readiness.AllReady ? ImUiTone.Success : ImUiTone.Warning, "##SoloPlay",
                     _readiness.AllReady ? "Play on every client" : $"Play. {_readiness.Total - _readiness.Ready} bard(s) not ready", size))
        {
            _solo.Play();
        }

        ImGui.SameLine();
        if (ImUi.IconButtonStyled(FontAwesomeIcon.Stop, ImUiTone.Danger, "##SoloStop",
                "Stop, go back to the start and put the instruments away on every client.\nPause keeps them in hand.", size))
            _solo.Stop();
    }

    private void DrawSongButtons(SoloSession session)
    {
        var size = Style.Dimensions.ButtonLarge;
        if (ImUi.IconButton(FontAwesomeIcon.SyncAlt, "##SoloReload",
                "Reload the song, as if it was opened again: reads the file and assigns the tracks again, over the changes made here.\n" +
                "Use it after editing the file or changing the track assignment rules.", size: size))
            Open(session.FilePath);

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##SoloOpen", "Open another MIDI file", size: size))
            PickFile();

        ImGui.SameLine();
        var loaded = _playback.Current?.FilePath;
        using (ImRaii.Disabled(string.IsNullOrEmpty(loaded)))
        {
            if (ImUi.IconButton(FontAwesomeIcon.FileImport, "##SoloUseLoaded", GetLoadedSongTooltip(loaded), size: size))
                Open(loaded!);
        }
    }

    private void DrawInstrumentButtons()
    {
        var size = Style.Dimensions.ButtonLarge;
        if (ImUi.IconButton(FontAwesomeIcon.Guitar, "##SoloEquipAll",
                "Equip all: every bard loads the song and equips the instrument of its track, here and on the other computers.\n" +
                "Play does it too, but equipping before starts the song about 1 s sooner.", size: size))
            _solo.PrepareAgain();

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.HandPaper, "##SoloUnequipAll",
                "Unequip all: every client puts its instrument away. The song stays where it is.", size: size))
            _solo.UnequipAll();
    }

    /// <summary>
    /// How many bards can play, and what stops the others, in sight whatever is folded below. Always one line, so nothing
    /// under it moves: the tooltip has all the problems.
    /// </summary>
    private void DrawReadiness(SoloSession session)
    {
        ImGui.AlignTextToFramePadding();
        if (_readiness.Total == 0)
        {
            ImGui.TextColored(Style.Colors.Yellow, "No track has a bard.");
            return;
        }

        var text = $"{_readiness.Ready} of {_readiness.Total} bards ready";
        if (_readiness.LoadingCount > 0) text += $", {_readiness.LoadingCount} loading";
        if (_readiness.SilentCount > 0) text += $", {_readiness.SilentCount} not answering";
        ImGui.TextColored(_readiness.AllReady ? Style.Colors.Green : Style.Colors.Yellow, text);

        var problems = _readiness.Problems;
        if (problems.Count == 0)
            return;

        if (_host.IsSharing && _solo.IsHost && problems.FirstOrDefault(p => p is { MissingSong: true, Solved: false }) is { } missing)
            DrawSendMissing(session, missing.Cid);
        var first = problems[0];
        ImGui.SameLine();
        ImGui.TextColored(first.Solved ? Style.Colors.Gray : Style.Colors.Red,
            GetProblemText(first) + (problems.Count > 1 ? $"  (+{problems.Count - 1})" : ""));
        ImUi.ToolTip(string.Join('\n', problems.Select(GetProblemText)));
    }

    private string GetProblemText(SoloReadiness.Problem problem)
        => $"{NameOf(problem.Cid)}: {problem.Text}{(problem.Solved ? " (solved)" : "")}";

    private void DrawOptions(SoloSession session)
    {
        var settings = session.Settings;
        var summary = (settings.Correct ? "Delays corrected" : "Delays not corrected")
                      + (settings.LeadIn == SoloLeadInKind.Off ? "" : $", lead-in: {LeadInNames[(int)settings.LeadIn].ToLowerInvariant()}");
        using var card = ImUi.CollapsibleCard("Options###SoloOptions", FontAwesomeIcon.Cog, trailing: summary, defaultOpen: false);
        if (!card.Open)
            return;
        using var disabled = ImRaii.Disabled(!_solo.IsHost || !_solo.CanEdit);

        var correct = settings.Correct;
        if (ImUi.SettingToggle("Correct delays", ref correct,
                "The game delays each bard by a different amount, drawn again after every rest of about 3 s.\n" +
                "The clients measure it and each bard makes up for its own. It takes about 1 s after the bard's first note.\n\n" +
                "Off: the bards only start together. Useful to compare."))
            _solo.SetOptions(settings with { Correct = correct });

        var compensate = settings.Compensate;
        if (ImUi.SettingToggle("Instrument attack", ref compensate,
                "Some instruments sound later than others after the key is pressed: the fast ones wait, as in an ensemble.\n" +
                "Uses the compensation settings of the ensemble."))
            _solo.SetOptions(settings with { Compensate = compensate });

        var leadIn = (int)settings.LeadIn;
        if (ImUi.SettingCombo("Lead-in", ref leadIn, LeadInNames,
                "Notes every bard plays about 2 s before the song, for everyone around to hear.\n" +
                "The delays are measured on the first one, so the song starts already corrected.\n" +
                "Off: the first second of the song may sound apart."))
            _solo.SetOptions(settings with { LeadIn = (SoloLeadInKind)leadIn });

        var switchMs = _switchMs ?? settings.SwitchMs;
        if (ImUi.SettingInt("Time to change the instrument (ms)", ref switchMs, 500, 5000, DefaultSettings.SwitchMs, 100,
                "Time each change needs between two notes of a bard with several instruments.\n" +
                "Lower: fewer notes left out where the gap is short, but the first ones after it may be lost.\n" +
                "Bard details shows how long the last change really took."))
            _switchMs = switchMs;
        // Each change makes every client load the song again: only the final value counts
        if (_switchMs is { } picked && !ImUi.SettingFieldActive)
        {
            _switchMs = null;
            if (picked != settings.SwitchMs)
                _solo.SetOptions(settings with { SwitchMs = picked });
        }
    }

    private static readonly SoloSongSettings DefaultSettings = new();
    private TimeSpan? _seekTo;
    private int? _switchMs;
    private static readonly string[] LeadInNames = ["Off", "Single note", "Riff"];

    private void DrawTracks(SoloSession session)
    {
        var unassigned = session.Tracks.Count(t => t.Cid == 0);
        using var card = ImUi.CollapsibleCard("Tracks###SoloTracks", FontAwesomeIcon.Music,
            trailing: unassigned == 0 ? $"{session.Tracks.Count}" : $"{session.Tracks.Count}, {unassigned} without a bard");
        if (!card.Open)
            return;

        if (_solo.IsHost)
        {
            if (ImGui.Button("Auto-assign##SoloAssign"))
                _solo.AssignAgain();
            ImUi.ToolTip("Gives the tracks to the connected clients again, over the changes made here.\n" +
                         "Uses the track assignment rules (Settings > Ensemble) when they are on; else one track per bard, in order.");
            ImGui.SameLine();
            ImUi.TextMuted(_solo.AssignedByRules ? "Assigned by the track assignment rules"
                : _config.TrackAssignment.Enabled ? "The track assignment rules gave no track to a connected client: one track per bard, in order"
                : "Track assignment rules are off: one track per bard, in order");
        }

        using var table = ImRaii.Table("##SoloTrackTable", 5, TableFlags);
        if (!table)
            return;

        ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 24 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Instrument", ImGuiTableColumnFlags.WidthFixed, 72 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Bard", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Transpose", ImGuiTableColumnFlags.WidthFixed, 100 * ImGuiHelpers.GlobalScale);
        ImGui.TableHeadersRow();

        foreach (var track in session.Tracks)
        {
            using var id = ImRaii.PushId(track.Index);
            var info = _solo.Score?.Tracks.ElementAtOrDefault(track.Index);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.Text((track.Index + 1).ToString());

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.Text(info?.Name ?? $"Track {track.Index + 1}");
            if (info != null)
                ImUi.ToolTip($"{info.Name}: {info.NoteCount} notes");

            using (ImRaii.Disabled(!_solo.IsHost))
            {
                ImGui.TableNextColumn();
                var instrument = track.Instrument;
                if (InstrumentPicker.Draw("##SoloInstrument", ref instrument, ImGuiHelpers.ScaledVector2(24, 24)))
                    _solo.SetTrack(track with { Instrument = instrument });

                ImGui.TableNextColumn();
                DrawBardCombo(track);

                ImGui.TableNextColumn();
                var transpose = track.Transpose;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputInt("##SoloTranspose", ref transpose, 12, 1))
                    _solo.SetTrack(track with { Transpose = Math.Clamp(transpose, -60, 60) });
            }
        }
    }

    private (string Text, System.Numerics.Vector4 Color) GetStatusText(ulong cid, SoloBardStatus? status, IReadOnlyList<ulong> cast) => status switch
    {
        null => ("No answer", Style.Colors.Gray),
        // Between loading the song and taking the instrument: nothing to solve yet
        { State: SoloBardState.Problem } when cast.Contains(cid) && !_readiness.HasProblem(cid) => ("Preparing...", Style.Colors.Yellow),
        { State: SoloBardState.Problem } => (status.Problem, Style.Colors.Red),
        { State: SoloBardState.Loading } => ("Loading...", Style.Colors.Yellow),
        _ when !cast.Contains(cid) => ("Listens", Style.Colors.Gray),
        { State: SoloBardState.Switching } => ("Changing the instrument...", Style.Colors.Yellow),
        { State: SoloBardState.Playing } => ("Playing", Style.Colors.Green),
        _ => ("Ready", Style.Colors.Green),
    };

    private void DrawBardCombo(SoloTrack track)
    {
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##SoloBard", track.Cid == 0 ? "(nobody)" : NameOf(track.Cid));
        if (!combo)
            return;

        if (ImGui.Selectable("(nobody)##none", track.Cid == 0))
            _solo.SetTrack(track with { Cid = 0 });
        foreach (var member in _network.Roster)
        {
            if (ImGui.Selectable($"{GetLabel(member)}##{member.Cid}", member.Cid == track.Cid))
                _solo.SetTrack(track with { Cid = member.Cid });
        }
    }

    private void DrawBards(SoloSession session, IReadOnlyList<ulong> cast)
    {
        using var card = ImUi.CollapsibleCard("Bard details###SoloBards", FontAwesomeIcon.Users, trailing: GetBardsSummary(cast), defaultOpen: false);
        if (!card.Open)
            return;

        using var table = ImRaii.Table("##SoloBardTable", 4, TableFlags);
        if (!table)
            return;

        ImGui.TableSetupColumn("Bard", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Correction", ImGuiTableColumnFlags.WidthFixed, 80 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Skipped", ImGuiTableColumnFlags.WidthFixed, 60 * ImGuiHelpers.GlobalScale);
        ImGui.TableHeadersRow();

        foreach (var cid in cast.Union(_network.Roster.Select(m => m.Cid)))
        {
            var status = _solo.Bards.GetValueOrDefault(cid);
            ImGui.TableNextColumn();
            ImGui.Text(NameOf(cid));

            ImGui.TableNextColumn();
            var (text, color) = GetStatusText(cid, status, cast);
            ImGui.TextColored(color, text);
            if (status is { MissingSong: true } && _host.IsSharing && _solo.IsHost)
                DrawSendMissing(session, cid);
            if (status != null && !cast.Contains(cid))
                ImUi.ToolTip("Plays nothing: it hears what the audience hears, so the correction trusts its measures first.");
            if (status is { Switches: > 0 } or { Unplayable: > 0 })
            {
                ImUi.TextMuted($"Instrument changes: {status.SwitchesDone} of {status.Switches}" + (status is { SwitchesDone: > 0, LastSwitchMs: { } took } ? $", last one took {took} ms" : ""));
                ImUi.ToolTip("Changes done / changes in this bard's part of the loaded song.");
                if (status.Unplayable > 0)
                {
                    ImGui.TextColored(Style.Colors.Yellow, $"{status.Unplayable} note(s) left out");
                    ImUi.ToolTip("There is no time to change the instrument for them, or their track has no instrument.\n" +
                                 "Give one of the tracks to another bard to hear them.");
                }
            }

            ImGui.TableNextColumn();
            if (status?.CorrectionMs is { } ms)
                ImGui.Text($"{ms:+0;-0;0} ms");
            else
                ImUi.TextMuted("-");
            ImUi.ToolTip("How much this bard waits (+) or goes ahead (-) to sound with the others. Measured again after each long rest.");

            ImGui.TableNextColumn();
            ImGui.Text((status?.Skipped ?? 0).ToString());
            ImUi.ToolTip("Notes left out since the song started or was moved, because their time had already passed\nor the instrument was not ready.");
        }
    }

    private string GetBardsSummary(IReadOnlyList<ulong> cast)
    {
        var statuses = cast.Select(cid => _solo.Bards.GetValueOrDefault(cid)).OfType<SoloBardStatus>().ToList();
        var parts = new List<string>();
        var corrections = statuses.Where(b => b.CorrectionMs != null).Select(b => Math.Abs(b.CorrectionMs!.Value)).ToList();
        if (corrections.Count > 0) parts.Add($"correction up to {corrections.Max()} ms");
        if (statuses.Sum(b => b.Skipped) is > 0 and var skipped) parts.Add($"{skipped} skipped");
        if (statuses.Sum(b => b.Unplayable) is > 0 and var leftOut) parts.Add($"{leftOut} left out");
        return string.Join(", ", parts);
    }

    private static List<ulong> GetCast(SoloSession session)
        => session.Tracks.Select(t => t.Cid).Where(cid => cid != 0).Distinct().ToList();

    private string NameOf(ulong cid) => _network.Find(cid) is { } member ? GetLabel(member) : "(offline)";

    private static string GetLabel(SoloMember member) => SoloNetwork.IsRemote(member) ? $"{member.Name} (remote)" : member.Name;
}
