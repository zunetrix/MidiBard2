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
    private bool _opening;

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
        if (_solo.Session is not { } session)
        {
            ImGui.Spacing();
            ImGui.TextWrapped(_network.Link == null
                ? "Every client plays its own track of the song, solo, no party needed. Open a song to start a session."
                : "Waiting for the host to open a song.");
            ImGui.Spacing();
            DrawComputers();
            return;
        }

        ImGui.Spacing();
        DrawTransport(session);
        ImGui.Spacing();
        using (ImUi.Card("Tracks##SoloTracks", FontAwesomeIcon.Music))
            DrawTracks(session);
        ImGui.Spacing();
        using (ImUi.Card("Bards##SoloBards", FontAwesomeIcon.Users))
            DrawBards(session);
        ImGui.Spacing();
        DrawComputers();
    }

    private void DrawSong()
    {
        var follower = _solo.Session != null && !_solo.IsHost;
        using (ImRaii.Disabled(follower || _network.Link != null || _opening || _solo.Session?.State == SoloPlayState.Playing))
        {
            if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##SoloOpen", "Open a MIDI file"))
            {
                _fileDialog.FileDialogManager.OpenFileDialog(
                    title: "Solo Sync: MIDI file",
                    filters: "MIDI{.mid,.midi}",
                    selectionCountMax: 1,
                    callback: (result, paths) =>
                    {
                        if (result && paths.Count > 0)
                            Open(paths[0]);
                    });
            }

            ImGui.SameLine();
            var loaded = _playback.Current?.FilePath;
            using (ImRaii.Disabled(string.IsNullOrEmpty(loaded)))
            {
                if (ImGui.Button("Use the loaded song##SoloUseLoaded"))
                    Open(loaded!);
            }
            ImUi.ToolTip(string.IsNullOrEmpty(loaded)
                ? "Load a song in the main window first. Songs of the online library need to be saved to a file."
                : $"The song loaded in the main window: {Path.GetFileNameWithoutExtension(loaded)}");
        }

        if (_solo.Session is { } session)
        {
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.SignOutAlt, "##SoloLeave", _solo.IsHost ? "End the session on every client" : "Leave the session on this client"))
            {
                _solo.Leave();
                return;
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Path.GetFileNameWithoutExtension(session.FilePath));
            if (follower)
            {
                ImGui.SameLine();
                ImUi.TextMuted($"(hosted by {NameOf(session.HostCid)})");
            }
        }

        if (_error is { } error)
            ImGui.TextColored(Style.Colors.Red, error);
    }

    private void Open(string filePath)
    {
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
        using var disabled = ImRaii.Disabled(!_solo.IsHost);

        if (session.State == SoloPlayState.Playing)
        {
            if (ImUi.IconButton(FontAwesomeIcon.Pause, "##SoloPause", "Pause"))
                _solo.Pause();
        }
        else
        {
            var waiting = GetCast(session).Count(cid => _solo.Bards.GetValueOrDefault(cid)?.State != SoloBardState.Ready);
            if (ImUi.IconButton(FontAwesomeIcon.Play, "##SoloPlay",
                    waiting == 0 ? "Play on every client" : $"Play. {waiting} bard(s) not ready: see below",
                    waiting == 0 ? Style.Colors.Green : Style.Colors.Yellow))
                _solo.Play();
        }

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Stop, "##SoloStop", "Stop, go back to the start and put the instruments away on every client.\nPause keeps them in hand."))
            _solo.Stop();

        ImGui.SameLine();
        using (ImRaii.Disabled(!_solo.CanEdit))
        {
            if (ImUi.ButtonStyled("Equip all##SoloEquipAll", ImUiTone.Primary))
                _solo.PrepareAgain();
            ImUi.ToolTip("Every bard loads the song and equips the instrument of its track, here and on the other computers.\n" +
                         "Play does it too, but equipping before starts the song about 1 s sooner.");

            ImGui.SameLine();
            if (ImUi.ButtonStyled("Unequip all##SoloUnequipAll", ImUiTone.Default))
                _solo.UnequipAll();
            ImUi.ToolTip("Every client puts its instrument away. The song stays where it is.");

            var settings = session.Settings;
            var correct = settings.Correct;
            if (ImGui.Checkbox("Correct delays##SoloCorrect", ref correct))
                _solo.SetOptions(settings with { Correct = correct });
            ImUi.ToolTip("The game delays each bard by a different amount, drawn again after every rest of about 3 s.\n" +
                         "The clients measure it and each bard makes up for its own. It takes about 1 s after the bard's first note.\n\n" +
                         "Off: the bards only start together. Useful to compare.");

            var compensate = settings.Compensate;
            ImGui.SameLine();
            if (ImGui.Checkbox("Instrument attack##SoloCompensate", ref compensate))
                _solo.SetOptions(settings with { Compensate = compensate });
            ImUi.ToolTip("Some instruments sound later than others after the key is pressed: the fast ones wait, as in an ensemble.\n" +
                         "Uses the compensation settings of the ensemble.");

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Lead-in:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110 * ImGuiHelpers.GlobalScale);
            using (var combo = ImRaii.Combo("##SoloLeadIn", LeadInNames[(int)settings.LeadIn]))
            {
                for (var i = 0; combo.Success && i < LeadInNames.Length; i++)
                {
                    if (ImGui.Selectable(LeadInNames[i], i == (int)settings.LeadIn))
                        _solo.SetOptions(settings with { LeadIn = (SoloLeadInKind)i });
                }
            }
            ImUi.ToolTip("Notes every bard plays about 2 s before the song, for everyone around to hear.\n" +
                         "The delays are measured on the first one, so the song starts already corrected.\n" +
                         "Off: the first second of the song may sound apart.");

            ImGui.SameLine();
            var switchMs = _switchMs ?? settings.SwitchMs;
            ImGui.SetNextItemWidth(110 * ImGuiHelpers.GlobalScale);
            if (ImGui.InputInt("ms to change the instrument##SoloSwitchMs", ref switchMs, 100, 500))
                _switchMs = Math.Clamp(switchMs, 500, 5000);
            // Each change makes every client load the song again: only the final value counts
            if (_switchMs is { } picked && !ImGui.IsItemActive())
            {
                _switchMs = null;
                if (picked != settings.SwitchMs)
                    _solo.SetOptions(settings with { SwitchMs = picked });
            }
            ImUi.ToolTip("Time each change needs between two notes of a bard with several instruments.\n" +
                         "Lower: fewer notes left out where the gap is short, but the first ones after it may be lost.\n" +
                         "The Bards table shows how long the last change really took.");
        }

        var position = TimeSpan.FromMilliseconds(Math.Max(0, _solo.PositionMs));
        if (_solo.Score is { } score)
        {
            if (ImUi.SeekBar("SoloSeek", position, TimeSpan.FromMilliseconds(score.DurationMs), out var seekTo))
                _seekTo = seekTo;
            // Each move restarts every client: only the last one counts
            if (_seekTo is { } target && !ImGui.IsItemActive())
            {
                _seekTo = null;
                _solo.Seek(target.TotalMilliseconds);
            }
        }
        else
        {
            ImGui.TextUnformatted(ImUi.FormatPlaybackTime(position));
        }

        ImUi.TextMuted("Listen from a client that is not playing: a bard hears its own notes almost 2 s before the others'.");
    }

    private TimeSpan? _seekTo;
    private int? _switchMs;
    private static readonly string[] LeadInNames = ["Off", "Single note", "Riff"];

    private void DrawTracks(SoloSession session)
    {
        using var disabled = ImRaii.Disabled(!_solo.IsHost);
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
            ImGui.TextUnformatted((track.Index + 1).ToString());

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(info?.Name ?? $"Track {track.Index + 1}");
            if (info != null)
                ImUi.ToolTip($"{info.Name}: {info.NoteCount} notes");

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

    private void DrawBards(SoloSession session)
    {
        using var table = ImRaii.Table("##SoloBardTable", 4, TableFlags);
        if (!table)
            return;

        ImGui.TableSetupColumn("Bard", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Correction", ImGuiTableColumnFlags.WidthFixed, 80 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Skipped", ImGuiTableColumnFlags.WidthFixed, 60 * ImGuiHelpers.GlobalScale);
        ImGui.TableHeadersRow();

        var cast = GetCast(session);
        foreach (var cid in cast.Union(_network.Roster.Select(m => m.Cid)))
        {
            var status = _solo.Bards.GetValueOrDefault(cid);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(NameOf(cid));

            ImGui.TableNextColumn();
            var (text, color) = status switch
            {
                null => ("No answer", Style.Colors.Gray),
                { State: SoloBardState.Problem } => (status.Problem, Style.Colors.Red),
                { State: SoloBardState.Loading } => ("Loading...", Style.Colors.Yellow),
                _ when !cast.Contains(cid) => ("Listens", Style.Colors.Gray),
                { State: SoloBardState.Switching } => ("Changing the instrument...", Style.Colors.Yellow),
                { State: SoloBardState.Playing } => ("Playing", Style.Colors.Green),
                _ => ("Ready", Style.Colors.Green),
            };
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
                ImGui.TextUnformatted($"{ms:+0;-0;0} ms");
            else
                ImUi.TextMuted("-");
            ImUi.ToolTip("How much this bard waits (+) or goes ahead (-) to sound with the others. Measured again after each long rest.");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted((status?.Skipped ?? 0).ToString());
            ImUi.ToolTip("Notes left out since the song started or was moved, because their time had already passed\nor the instrument was not ready.");
        }
    }

    private static List<ulong> GetCast(SoloSession session)
        => session.Tracks.Select(t => t.Cid).Where(cid => cid != 0).Distinct().ToList();

    private string NameOf(ulong cid) => _network.Find(cid) is { } member ? GetLabel(member) : "(offline)";

    private static string GetLabel(SoloMember member) => SoloNetwork.IsRemote(member) ? $"{member.Name} (remote)" : member.Name;
}
