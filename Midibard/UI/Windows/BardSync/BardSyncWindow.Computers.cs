using System.IO;
using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.BardSync;
using MidiBard.BardSync.Link;

namespace MidiBard;

/// <summary>Playing with other computers: the host shares an invite, the others connect with it.</summary>
internal sealed partial class BardSyncWindow
{
    private string _invite = "";
    private bool _connectEveryClient = true;
    private string? _connectError;

    // Not sharing and not connected: which of the two the user is setting up
    private bool _joining;

    private void DrawComputers()
    {
        var (summary, warning) = GetComputersSummary();
        using var card = ImUi.CollapsibleCard("Other computers###SyncComputers", ref _computersOpen, FontAwesomeIcon.NetworkWired,
            trailing: summary, badge: warning, badgeTone: ImUiTone.Warning);
        if (!card.Open)
            return;

        if (_network.Link is { } link)
        {
            DrawLink(link);
            ImGui.Spacing();
            DrawReceivedSongs();
            return;
        }
        if (_host.IsSharing)
        {
            DrawSharing();
            return;
        }

        if (ImGui.RadioButton("Share my session##SyncRoleHost", !_joining))
            _joining = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Connect to a host##SyncRoleJoin", _joining))
            _joining = true;
        ImGui.Spacing();

        if (_joining)
            DrawConnect();
        else
            DrawSharing();
        // Whatever the role: another client of this computer may have started the connection
        if ((_connectError ?? _network.LinkProblem) is { } problem)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Yellow))
                ImGui.TextWrapped(problem);
        }
        if (_joining)
        {
            ImGui.Spacing();
            DrawReceivedSongs();
        }
    }

    /// <summary>What the folded card has to tell: who is connected, or that something needs attention.</summary>
    private (string? Summary, string? Warning) GetComputersSummary()
    {
        if (_network.Link is { } link)
            return link.IsConnected ? ("Connected to the host", null) : (null, "Not connected");
        if (_host.IsSharing)
        {
            if (!_remoteControl.IsListening) return (null, "Server off");
            if (_tunnel.PublicUrl is not { Length: > 0 }) return (null, "Tunnel not ready");
            return ($"Sharing, {_host.Remotes.Count} connected", null);
        }
        return (null, (_connectError ?? _network.LinkProblem) != null ? "Connection problem" : null);
    }

    // ==================== Host ====================

    private void DrawSharing()
    {
        if (!_host.IsSharing)
        {
            if (ImGui.Button("Share with other computers##SyncShare"))
                _host.Share();
            ImUi.ToolTip("Creates an invite for bards of other computers. They connect through this client's tunnel.\n" +
                         "The invite only gives access to Bard Sync, not to the remote control.");
            if (_network.HasRemotes)
            {
                ImGui.SameLine();
                ImUi.TextMuted("Another client of this computer shares the session.");
            }

            return;
        }

        if (ImGui.Button("Stop sharing##SyncUnshare"))
        {
            _host.Stop();
            return;
        }
        ImUi.ToolTip("Disconnects the other computers. The invite stops working.");

        ImGui.SameLine();
        if (!_remoteControl.IsListening)
        {
            ImGui.TextColored(Style.Colors.Yellow, "The remote control server is off on this client: turn it on in Settings > Remote control.");
        }
        else if (_tunnel.PublicUrl is not { Length: > 0 } url)
        {
            ImGui.TextColored(Style.Colors.Yellow, $"The tunnel is not ready ({_remoteControl.TunnelStatusText}): turn it on in Settings > Remote control.");
        }
        else
        {
            if (ImGui.Button("Copy invite##SyncCopyInvite"))
                ImGui.SetClipboardText(new SyncInvite(url, _host.Key ?? "").ToString());
            ImUi.ToolTip("Send it only to who will play: whoever has it can connect until you stop sharing.\n" +
                         "The address may change when the tunnel restarts: copy the invite again then.");
        }

        var remotes = _host.Remotes;
        if (remotes.Count == 0)
        {
            ImUi.TextMuted("Nobody connected yet.");
            return;
        }

        using (var table = ImRaii.Table("##SyncRemotes", 2, TableFlags))
        {
            if (table)
            {
                ImGui.TableSetupColumn("Remote bard", ImGuiTableColumnFlags.WidthStretch, 3);
                ImGui.TableSetupColumn("Connection", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableHeadersRow();
                foreach (var remote in remotes)
                {
                    ImGui.TableNextColumn();
                    ImGui.Text(remote.Member.Name);
                    ImGui.TableNextColumn();
                    if (remote.Ready)
                        ImGui.Text($"{remote.RoundTripMs:0} ms");
                    else
                        ImGui.TextColored(Style.Colors.Yellow, "Comparing the clocks...");
                    ImUi.ToolTip("Round trip through the tunnel. Notes do not travel through it: a slow one does not delay them.\n" +
                                 "The clocks of the two computers are compared with it, so a steady one matters more than a fast one.");
                }
            }
        }

        if (ImGui.Button("Send songs...##SyncSendSongs"))
            _windows.Open<SyncSongsWindow>();
        ImUi.ToolTip("Choose MIDI files to send to every connected computer.");
    }

    private void DrawSendMissing(SyncSession session, ulong cid)
    {
        if (_host.Remotes.All(r => r.Member.Cid != cid))
            return;
        ImGui.SameLine();
        using (ImRaii.Disabled(_host.IsSendingSongs || session.State == SyncPlayState.Playing || !File.Exists(session.FilePath)))
        {
            if (ImGui.SmallButton($"Send it##SyncSendMissing{cid}"))
                _ = _host.SendSongsAsync([session.FilePath]);
        }
        ImUi.ToolTip("Sends this song to every connected computer that does not have it. Not while playing.");
    }

    // ==================== Remote ====================

    private void DrawConnect()
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 90 * ImGuiHelpers.GlobalScale);
        ImGui.InputTextWithHint("##SyncInvite", "Paste the invite here", ref _invite, 300, ImGuiInputTextFlags.Password);
        ImGui.SameLine();
        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(_invite)))
        {
            if (ImGui.Button("Connect##SyncConnect"))
            {
                _connectError = _network.Connect(_invite);
                if (_connectError == null && _connectEveryClient)
                    _network.ConnectOthers(_invite);
            }
        }
        ImUi.SettingToggle("Every client of this computer", ref _connectEveryClient,
            "For computers other than the host's: the clients of the host's computer take part without connecting.");
    }

    private void DrawLink(SyncLinkClient link)
    {
        var (text, color) = link.IsConnected ? ("Connected to the host", Style.Colors.Green)
            : (link.StatusText, Style.Colors.Yellow);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
        if (!link.IsConnected)
            ImUi.TextMuted("Until you disconnect, this client takes no part in the sessions of its own computer.");

        if (ImGui.Button("Disconnect##SyncDisconnect"))
            _network.Disconnect();
        ImGui.SameLine();
        if (ImGui.Button("Disconnect every client##SyncDisconnectAll"))
        {
            _network.Disconnect();
            _network.ConnectOthers("");
        }
        ImGui.SameLine();
        if (ImGui.Button("Connect every client##SyncConnectOthers"))
            _network.ConnectOthers(link.Invite.ToString());
        ImUi.ToolTip("The other clients of this computer connect with the same invite (e.g. one that logged in later).");
    }

    private void DrawReceivedSongs()
    {
        var receive = _config.BardSyncReceiveSongs;
        if (ImUi.SettingToggle("Accept songs from the host", ref receive,
                "The host chooses which songs to send. Only MIDI files are accepted, and no file is ever overwritten.\n" +
                "Songs you already have, in this folder or with the same name in the library, are not sent again."))
        {
            _config.BardSyncReceiveSongs = receive;
            SaveSongSettings();
        }

        using (ImUi.SettingRow("Folder for received songs", width: ImUi.GetIconButtonWidth(FontAwesomeIcon.FolderOpen)))
            DrawSongFolderButton();
        ImUi.SettingPath(_network.SongFolder);
    }

    private void DrawSongFolderButton()
    {
        if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##SyncSongFolder", "Choose the folder for received songs"))
        {
            _fileDialog.FileDialogManager.OpenFolderDialog(
                "Folder for songs received in Bard Sync",
                (ok, path) =>
                {
                    if (!ok || !Directory.Exists(path))
                        return;
                    _config.BardSyncSongFolder = path;
                    SaveSongSettings();
                },
                Directory.Exists(_network.SongFolder) ? _network.SongFolder : null);
        }
    }

    private void SaveSongSettings()
    {
        _config.SaveInBackground();
        _ipc.BardSyncSongSettings(_config.BardSyncSongFolder, _config.BardSyncReceiveSongs);
    }
}
