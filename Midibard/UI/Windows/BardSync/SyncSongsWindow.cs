using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using MidiBard.BardSync;
using MidiBard.BardSync.Link;
using MidiBard.Playlist;

namespace MidiBard;

/// <summary>Chooses songs of the library, a playlist or the disk and sends them to the computers connected to Bard Sync.</summary>
internal sealed class SyncSongsWindow : ThemedWindow
{
    private const ImGuiTableFlags TableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY;

    private sealed record Source(string Name, IReadOnlyList<string> Paths);

    private readonly DatabaseAccessor _database;
    private readonly SyncLinkHost _host;
    private readonly BardSyncService _sync;
    private readonly FileDialogService _fileDialog;

    private volatile IReadOnlyList<Source> _sources = [];
    private readonly List<string> _files = [];
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private int _source;
    private string _filter = "";

    public SyncSongsWindow(DatabaseAccessor database, SyncLinkHost host, BardSyncService sync, FileDialogService fileDialog)
        : base($"{Plugin.Name} Bard Sync: send songs###SyncSongsWindow")
    {
        _database = database;
        _host = host;
        _sync = sync;
        _fileDialog = fileDialog;

        Size = ImGuiHelpers.ScaledVector2(520, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = ImGuiHelpers.ScaledVector2(400, 360) };
    }

    public override void OnOpen()
    {
        base.OnOpen();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            if (!_database.IsAvailable)
                return;
            var library = await _database.SongRepository.GetAllSongsAsync();
            var playlists = await _database.PlaylistRepository.GetAllWithSongsAsync();
            _sources =
            [
                new Source("Library", GetPaths(library)),
                .. playlists.OrderBy(p => p.Name).Select(p => new Source(p.Name, GetPaths(p.Songs.Select(s => s.Song)))),
            ];
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[BardSync] could not read the library");
        }
    }

    private static List<string> GetPaths(IEnumerable<Song?> songs)
        => songs.Select(s => s?.FilePath).OfType<string>().Where(SyncSongStore.IsMidiFile).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public override void Draw()
    {
        var sources = _sources;
        // "Files" comes after the library and the playlists
        _source = Math.Clamp(_source, 0, sources.Count);
        ImGui.SetNextItemWidth(180 * ImGuiHelpers.GlobalScale);
        using (var combo = ImRaii.Combo("##SyncSongsSource", GetName(sources, _source)))
        {
            for (var i = 0; combo.Success && i <= sources.Count; i++)
            {
                if (ImGui.Selectable($"{GetName(sources, i)}##{i}", i == _source))
                    _source = i;
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Add files...##SyncSongsAdd"))
        {
            _fileDialog.FileDialogManager.OpenFileDialog(
                title: "MIDI files to send",
                filters: "MIDI{.mid,.midi}",
                selectionCountMax: 0,
                callback: (ok, paths) =>
                {
                    if (!ok)
                        return;
                    _files.AddRange(paths.Where(p => SyncSongStore.IsMidiFile(p) && !_files.Contains(p, StringComparer.OrdinalIgnoreCase)));
                    _selected.UnionWith(paths.Where(SyncSongStore.IsMidiFile));
                    _source = _sources.Count;
                });
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##SyncSongsFilter", "Search", ref _filter, 100);

        var paths = _source < sources.Count ? sources[_source].Paths : _files;
        var shown = string.IsNullOrWhiteSpace(_filter)
            ? paths
            : paths.Where(p => Path.GetFileNameWithoutExtension(p).Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        if (ImGui.Button("Select shown##SyncSongsAll"))
            _selected.UnionWith(shown);
        ImGui.SameLine();
        if (ImGui.Button("Clear selection##SyncSongsNone"))
            _selected.Clear();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImUi.TextMuted($"{shown.Count} shown, {_selected.Count} selected");

        var transfers = _host.Transfers;
        var height = ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() - (transfers.Count > 0 ? 170 * ImGuiHelpers.GlobalScale : 0);
        DrawSongs(shown, Math.Max(height, 80 * ImGuiHelpers.GlobalScale));
        DrawSend();
        if (transfers.Count > 0)
            DrawTransfers(transfers);
    }

    private static string GetName(IReadOnlyList<Source> sources, int index) => index < sources.Count ? sources[index].Name : "Files";

    private void DrawSongs(IReadOnlyList<string> paths, float height)
    {
        using var child = ImRaii.Child("##SyncSongsList", new System.Numerics.Vector2(0, height), true);
        if (!child)
            return;

        var clipper = new ImGuiListClipper();
        clipper.Begin(paths.Count);
        while (clipper.Step())
        {
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var path = paths[i];
                var selected = _selected.Contains(path);
                if (ImGui.Checkbox($"{Path.GetFileNameWithoutExtension(path)}##{i}", ref selected))
                {
                    if (selected)
                        _selected.Add(path);
                    else
                        _selected.Remove(path);
                }
                ImUi.ToolTip(path);
            }
        }
        clipper.End();
    }

    private void DrawSend()
    {
        if (_host.IsSendingSongs)
        {
            if (ImGui.Button("Cancel##SyncSongsCancel"))
                _host.CancelSongs();
            return;
        }

        var computers = _host.Remotes.Where(r => r.Ready).Select(r => r.Member.MachineId).Distinct().Count();
        var playing = _sync.Session?.State == SyncPlayState.Playing;
        using (ImRaii.Disabled(computers == 0 || playing || _selected.Count == 0))
        {
            if (ImGui.Button($"Send {_selected.Count} song(s) to {computers} computer(s)##SyncSongsSend"))
                _ = _host.SendSongsAsync(_selected.Order().ToList());
        }
        ImUi.ToolTip(computers == 0 ? "No computer is connected."
            : playing ? "Not while playing: it would disturb the connection."
            : "One copy per computer. Songs a computer already has are not sent again.");
    }

    private static void DrawTransfers(IReadOnlyList<SyncTransfer> transfers)
    {
        var failed = transfers.Count(t => t.State == SyncSongState.Failed);
        ImUi.TextMuted($"{transfers.Count(t => t.State == SyncSongState.Saved)} sent, {transfers.Count(t => t.State == SyncSongState.AlreadyThere)} already there, {failed} failed");

        using var table = ImRaii.Table("##SyncTransfers", 3, TableFlags, ImGui.GetContentRegionAvail());
        if (!table)
            return;
        ImGui.TableSetupColumn("Song", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("To", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Result", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        // Failures first; sorting keeps the order of the rest
        foreach (var transfer in transfers.OrderBy(t => t.State != SyncSongState.Failed))
        {
            ImGui.TableNextColumn();
            ImGui.Text(Path.GetFileNameWithoutExtension(transfer.FileName));
            ImGui.TableNextColumn();
            ImGui.Text(transfer.To);
            ImGui.TableNextColumn();
            var (text, color) = transfer.State switch
            {
                SyncSongState.Saved => ("Sent", Style.Colors.Green),
                SyncSongState.AlreadyThere => ("Already there", Style.Colors.Gray),
                SyncSongState.Failed => ($"Failed: {transfer.Problem}", Style.Colors.Red),
                _ => ("Sending...", Style.Colors.Yellow),
            };
            ImGui.TextColored(color, text);
            ImUi.ToolTip(text);
        }
    }
}
