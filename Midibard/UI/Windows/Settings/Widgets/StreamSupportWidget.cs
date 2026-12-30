using System;
using System.IO;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

using MidiBard.Ipc;
using MidiBard.Resources;

namespace MidiBard;

internal sealed class StreamSupportWidget : Widget
{
    private string? _editedFileName;

    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    private FileDialogService FileDialogService { get; }

    public StreamSupportWidget(Configuration config, IpcProvider ipcProvider, FileDialogService fileDialogService)
    {
        Config = config;
        IpcProvider = ipcProvider;
        FileDialogService = fileDialogService;
    }

    public override void Draw()
    {
        var cfg = Config;

        using (ImUi.Card("Now Playing", FontAwesomeIcon.FileAlt))
        {
            if (ImUi.SettingToggle(Language.setting_pref_stream_wite_song_name_to_file, ref cfg.EnableNowPlayingFileOutput))
                IpcProvider.SyncAllSettings();

            using var options = ImUi.SettingDependents(cfg.EnableNowPlayingFileOutput);

            var folder = Path.GetDirectoryName(cfg.NowPlayingFilePath) ?? "";
            using (ImUi.SettingRow(Language.common_output_folder_label, width: ImUi.GetIconButtonsWidth(FontAwesomeIcon.Folder, FontAwesomeIcon.FolderOpen)))
            {
                if (ImUi.IconButton(FontAwesomeIcon.Folder, "##BtnPickNowPlayingFolder", Language.common_action_change_folder))
                    _ = PickFolderAsync();

                ImGui.SameLine();
                if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##BtnOpenNowPlayingFolder", Language.common_action_open_folder))
                    WindowsApi.OpenFolder(folder);
            }
            ImUi.SettingPath(folder);

            var fileName = _editedFileName ?? Path.GetFileName(cfg.NowPlayingFilePath);
            if (ImUi.SettingTextWide(Language.common_file_name_label, ref fileName, 256,
                    action: new ImUiSettingAction(FontAwesomeIcon.File, Language.common_action_open_file, () => WindowsApi.OpenFile(cfg.NowPlayingFilePath))))
                _editedFileName = fileName;
            // the file is renamed once the edit is done
            if (_editedFileName is { } edited && !ImUi.SettingFieldActive)
            {
                _editedFileName = null;
                var valid = string.IsNullOrWhiteSpace(edited)
                    ? "midibard-now-playing.txt"
                    : !edited.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                        ? edited.TrimEnd('.') + ".txt"
                        : edited;
                cfg.NowPlayingFilePath = Path.Combine(folder, valid);
                IpcProvider.SyncAllSettings();
            }
        }
    }

    private async Task PickFolderAsync()
    {
        var tcs = new TaskCompletionSource<string?>();
        var currentFolder = Path.GetDirectoryName(Config.NowPlayingFilePath) ?? "";

        FileDialogService.FileDialogManager.OpenFolderDialog(
            "Select Now Playing Output Folder",
            (result, path) => tcs.TrySetResult(result && Directory.Exists(path) ? path : null),
            currentFolder);

        var selected = await tcs.Task;
        if (selected == null) return;

        var currentFileName = Path.GetFileName(Config.NowPlayingFilePath);
        Config.NowPlayingFilePath = Path.Combine(selected, currentFileName);
        IpcProvider.SyncAllSettings();
    }
}
