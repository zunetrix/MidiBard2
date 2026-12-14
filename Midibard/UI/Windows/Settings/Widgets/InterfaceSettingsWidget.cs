using System;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Ipc;
using MidiBard.Resources;

using ZuneCommon.Ui.Anim;

namespace MidiBard;

internal sealed class InterfaceSettingsWidget : Widget
{
    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    private FileDialogService FileDialogService { get; }
    private ServerBarProvider ServerBarProvider { get; }
    private SeasonalAnimator Seasonal { get; }

    public InterfaceSettingsWidget(Configuration config, IpcProvider ipcProvider, FileDialogService fileDialogService, ServerBarProvider serverBarProvider, SeasonalAnimator seasonal)
    {
        Config = config;
        IpcProvider = ipcProvider;
        FileDialogService = fileDialogService;
        ServerBarProvider = serverBarProvider;
        Seasonal = seasonal;
    }

    public override void Draw()
    {
        var cfg = Config;

        using (ImUi.Card("Main Window", FontAwesomeIcon.WindowMaximize))
        {
            if (ImGui.Checkbox(Language.setting_interface_show_now_playing, ref cfg.showNowPlayingInfo))
                IpcProvider.SyncAllSettings();
            ImUi.ToolTip(Language.setting_interface_show_now_playing);

            if (ImGui.Checkbox(Language.setting_interface_hide_player_info, ref cfg.hidePlayerInformationFromUi))
                IpcProvider.SyncAllSettings();
            ImUi.ToolTip(Language.setting_interface_hide_player_info);

            if (ImGui.Checkbox(Language.setting_general_show_server_bar_icon, ref cfg.ShowServerBarIcon))
            {
                IpcProvider.SyncAllSettings();
                ServerBarProvider.Update();
            }
        }

        ImGui.Spacing();

        using (ImUi.Card("Lists", FontAwesomeIcon.ListOl))
        {

            ImGui.Text(Language.setting_perf_playlist_rows);
            ImGui.SetNextItemWidth(ImGui.GetFrameHeight() * 4f);
            if (ImUi.InputIntWithReset("##PlaylistMaxRows", ref cfg.PlaylistMaxVisibleRows, 1, () => 15))
                cfg.PlaylistMaxVisibleRows = Math.Clamp(cfg.PlaylistMaxVisibleRows, 1, 20);
            ImUi.ToolTip(Language.setting_perf_playlist_rows_tooltip);

            ImGui.Spacing();
            ImGui.Text("Playlist song name");
            ImUi.HelpMarker("""
            How songs are named in the main window playlist, from the song's database fields.
            Leave empty to show the file name. The search matches the file name and this name.
            A song whose template gives an empty text shows its file name.

            Available tokens:
                {SongName}   - song name
                {Artist}     - artist
                {Year}       - release year
                {Duration}   - duration (m:ss)
                {Comments}   - comments
                {Tag[0]}     - first tag
                {Tag[1]}     - second tag  (and so on)

            Optional part: text in [[ ]] shows only when every token inside it has a value.

            Examples:
                Template:  {SongName} - {Artist}
                Display:   Bohemian Rhapsody - Queen

                Template:  [[{Artist} - ]]{SongName}
                Display:   Queen - Bohemian Rhapsody
                No artist: Bohemian Rhapsody
            """);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##PlaylistDisplayTemplate", "File name (e.g. {SongName} - {Artist})", ref cfg.PlaylistDisplayTemplate, 500))
                IpcProvider.SyncAllSettings();
        }

        ImGui.Spacing();

        // Saved and synced like the other settings (the party leader sends them).
        SeasonalAnimationSettingsUi.Draw(cfg.SeasonalAnimations, IpcProvider.SyncAllSettings, Seasonal);

        ImGui.Spacing();

        DrawPinnedImportFolders();
    }

    private void DrawPinnedImportFolders()
    {
        using var card = ImUi.CollapsibleCard(Language.setting_interface_pinned_import_folders, FontAwesomeIcon.Thumbtack,
            defaultOpen: false, badge: Config.PinnedImportFolders.Count.ToString());
        if (!card.Open) return;

        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Plus, ImUiTone.Primary, "##BtnAddPinnedFolder", Language.common_action_add_folder))
                AddPinnedFolderDialog();
            ImUi.HelpMarker(Language.setting_perf_pinned_folder_tooltip);

            ImGui.Spacing();

            var cfg = Config;

            if (ImGui.BeginTable("##PinnedFoldersTable", 3,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX |
                    ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableSetupColumn("Folder", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Options", ImGuiTableColumnFlags.WidthFixed);

                for (int i = 0; i < cfg.PinnedImportFolders.Count; i++)
                {
                    ImGui.PushID(i);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.Text($"{i + 1:00}");

                    ImGui.TableNextColumn();
                    ImGui.Selectable($"{cfg.PinnedImportFolders[i]}");

                    if (ImGui.BeginDragDropSource())
                    {
                        unsafe
                        {
                            ImGui.SetDragDropPayload("DND_PINNED_IMPORT_FOLDERS", new ReadOnlySpan<byte>(&i, sizeof(int)), ImGuiCond.None);
                            ImGui.Button($"({i + 1}) {cfg.PinnedImportFolders[i]}");
                        }
                        ImGui.EndDragDropSource();
                    }

                    using (ImRaii.PushColor(ImGuiCol.DragDropTarget, Style.Components.DragDropTarget))
                    {
                        if (ImGui.BeginDragDropTarget())
                        {
                            var payload = ImGui.AcceptDragDropPayload("DND_PINNED_IMPORT_FOLDERS");
                            bool isDropping;
                            unsafe { isDropping = !payload.IsNull; }

                            if (isDropping && payload.IsDelivery())
                            {
                                int originalIndex;
                                unsafe { originalIndex = *(int*)payload.Data; }
                                int offset = i - originalIndex;
                                if (offset != 0 && originalIndex + offset >= 0)
                                {
                                    cfg.PinnedImportFolders.MoveItemToIndex(originalIndex, originalIndex + offset);
                                    IpcProvider.SyncAllSettings();
                                    FileDialogService.OverwriteCustomPinnedFolders(cfg.PinnedImportFolders);
                                }
                            }
                            ImGui.EndDragDropTarget();
                        }
                    }

                    ImGui.TableNextColumn();
                    if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, $"##OpenPinned_{i}", Language.common_action_open_folder))
                        WindowsApi.OpenFolder(cfg.PinnedImportFolders[i]);

                    ImGui.SameLine();
                    if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, $"##RemovePinned_{i}", tone: ImUiTone.Danger))
                    {
                        cfg.PinnedImportFolders.SafeRemoveAt(i);
                        FileDialogService.OverwriteCustomPinnedFolders(cfg.PinnedImportFolders);
                    }

                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
        }
    }

    private void AddPinnedFolderDialog()
    {
        var cfg = Config;
        FileDialogService.FileDialogManager.OpenFolderDialog(
            "Select pinned folder",
            (result, filePath) =>
            {
                if (!result) return;
                cfg.PinnedImportFolders.Add(filePath);
                IpcProvider.SyncAllSettings();
                FileDialogService.OverwriteCustomPinnedFolders(cfg.PinnedImportFolders);
            },
            cfg.lastOpenedFolderPath);
    }
}
