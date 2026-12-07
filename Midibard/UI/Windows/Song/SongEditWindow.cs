using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using MidiBard.Extensions.Time;
using MidiBard.Playlist;
using MidiBard.Playlist.Helpers;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// Window for editing a Song. The song metadata is global (shared by every playlist).
/// When opened from a playlist, the playlist-scoped fields of that PlaylistSong are edited too.
/// </summary>
internal class SongEditWindow : ThemedWindow, IDisposable
{
    private const string WindowId = "###SongEditWindow";
    private const string ResyncPopupId = "##SongEditResyncPopup";

    private enum LoadStatus { Loading, Loaded, Failed }

    /// <summary>Editable values; file data (duration, validity, modification date) changes on file change or resync.</summary>
    private sealed class EditState
    {
        public string Name = string.Empty;
        public string Artist = string.Empty;
        public int ReleaseYear;
        public int Rating;
        public int PlayCount;
        public string Comments = string.Empty;
        public List<Tag> Tags = new();

        // file data
        public string FilePath = string.Empty;
        public TimeSpan Duration;
        public bool IsValid;
        public DateTime FileLastModifiedAt;

        // PlaylistSong fields (only when edited from a playlist)
        public bool IsPlayed;
        public DateTime AddedAt;

        public EditState Clone()
        {
            var clone = (EditState)MemberwiseClone();
            clone.Tags = Tags.ToList();
            return clone;
        }

        public bool SameValuesAs(EditState other) =>
            Name == other.Name
            && Artist == other.Artist
            && ReleaseYear == other.ReleaseYear
            && Rating == other.Rating
            && PlayCount == other.PlayCount
            && Comments == other.Comments
            && FilePath == other.FilePath
            && Duration == other.Duration
            && IsValid == other.IsValid
            && FileLastModifiedAt == other.FileLastModifiedAt
            && IsPlayed == other.IsPlayed
            && Tags.Select(t => t.Id).ToHashSet().SetEquals(other.Tags.Select(t => t.Id));
    }

    private Configuration Config { get; }
    private WindowManager Windows { get; }
    private PlaylistManager PlaylistManager { get; }
    private readonly DatabaseAccessor _database;
    private readonly SongImportHelper _importHelper;
    private readonly ImUi.Dialog _dialog = new("##SongEditDialog");

    private int _songId = -1;
    private int? _playlistId;
    private string _playlistName = string.Empty;

    // read-only song info
    private int? _syncId;
    private DateTime _createdAt;
    private DateTime? _lastPlayedAt;

    private LoadStatus _status = LoadStatus.Loading;
    private int _loadGeneration;
    private bool _isSaving;
    private bool _isResyncing;

    private EditState _edit = new();
    private EditState _original = new();
    private List<Tag> _availableTags = new();
    private int _hoveredTagId = -1;

    private bool _updateSongName;
    private string _filePathError = string.Empty;
    private string _saveError = string.Empty;
    private string _resyncMessage = string.Empty;

    // resync fields re-extracted from the file name (kept while the plugin runs, like the Song Collection sync)
    private bool _resyncName = true;
    private bool _resyncArtist = true;
    private bool _resyncYear = true;
    private bool _resyncRating;
    private bool _resyncComments;
    private bool _resyncTags;

    public SongEditWindow(Configuration config, WindowManager windows, PlaylistManager playlistManager, DatabaseAccessor database, SongImportHelper importHelper)
        : base($"{Plugin.Name} Edit Song{WindowId}")
    {
        _database = database;
        _database.Changed += OnLibraryChanged;
        Config = config;
        Windows = windows;
        PlaylistManager = playlistManager;
        _importHelper = importHelper;

        Size = ImGuiHelpers.ScaledVector2(620, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = ImGuiHelpers.ScaledVector2(420, 400) };
    }

    private bool IsDirty => _status == LoadStatus.Loaded && !_edit.SameValuesAs(_original);

    // ==================== Open / load ====================

    /// <summary>
    /// Opens the window on a song. With <paramref name="playlistId"/>, the playlist-scoped fields
    /// of the song in that playlist are shown too. Asks before dropping unsaved changes.
    /// </summary>
    public void EditSong(int songId, int? playlistId = null)
    {
        if (IsOpen && songId == _songId && playlistId == _playlistId)
        {
            BringToFront();
            return;
        }

        if (IsOpen && IsDirty)
        {
            _dialog.Confirm(Language.song_edit_unsaved_title, Language.song_edit_unsaved_message,
                Language.song_edit_discard, () => BeginEdit(songId, playlistId));
            BringToFront();
            return;
        }

        BeginEdit(songId, playlistId);
    }

    private void BeginEdit(int songId, int? playlistId)
    {
        ResetState();
        _songId = songId;
        _playlistId = playlistId;
        _ = LoadDataAsync(++_loadGeneration);
        IsOpen = true;
    }

    private async Task LoadDataAsync(int generation)
    {
        try
        {
            var song = await _database.SongService.GetByIdAsync(_songId);
            if (song == null)
            {
                FailLoad(generation, $"Song not found: {_songId}");
                return;
            }

            var state = new EditState
            {
                Name = song.Name ?? "",
                Artist = song.Artist ?? "",
                ReleaseYear = song.ReleaseYear,
                Rating = song.Rating,
                PlayCount = song.PlayCount,
                Comments = song.Comments ?? "",
                Tags = song.Tags.ToList(),
                FilePath = song.FilePath ?? "",
                Duration = song.Duration,
                IsValid = song.IsValid,
                FileLastModifiedAt = song.FileLastModifiedAt,
            };

            var playlistName = string.Empty;
            if (_playlistId is { } playlistId)
            {
                var playlist = await _database.PlaylistService.GetByIdAsync(playlistId);
                var playlistSong = playlist?.Songs.FirstOrDefault(ps => ps.Song?.Id == _songId);
                if (playlist == null || playlistSong == null)
                {
                    FailLoad(generation, $"Song {_songId} not found in playlist {playlistId}");
                    return;
                }

                playlistName = playlist.Name;
                state.IsPlayed = playlistSong.IsPlayed;
                state.AddedAt = playlistSong.AddedAt;
            }

            var allTags = await _database.TagService.GetAllAsync();
            var assignedIds = state.Tags.Select(t => t.Id).ToHashSet();
            var available = allTags.Where(t => !assignedIds.Contains(t.Id)).ToList();

            // a newer EditSong call replaced this one
            if (generation != _loadGeneration) return;

            _playlistName = playlistName;
            _syncId = song.SyncId;
            _createdAt = song.CreatedAt;
            _lastPlayedAt = song.LastPlayedAt;
            _availableTags = available;
            _edit = state;
            _original = state.Clone();
            _status = LoadStatus.Loaded;
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, "[SongEditWindow] Error loading song data");
            if (generation == _loadGeneration) _status = LoadStatus.Failed;
        }
    }

    private void FailLoad(int generation, string reason)
    {
        DalamudApi.PluginLog.Warning($"[SongEditWindow] {reason}");
        if (generation == _loadGeneration) _status = LoadStatus.Failed;
    }

    public override void OnClose()
    {
        ResetState();
        base.OnClose();
    }

    public void Dispose() => _database.Changed -= OnLibraryChanged;

    /// <summary>Tags were created, renamed, merged or deleted anywhere: follow them in the form.</summary>
    private void OnLibraryChanged(LibraryChange change)
    {
        if (IsOpen && (change & LibraryChange.Tags) != 0)
            _ = RefreshTagsAsync();
    }

    private async Task RefreshTagsAsync()
    {
        if (_songId < 0 || _status != LoadStatus.Loaded) return;
        var allTags = await _database.TagService.GetAllAsync();
        var tagById = allTags.ToDictionary(t => t.Id);

        // deleted tags leave the song (and the original, so this does not count as a change); renamed ones follow
        foreach (var state in new[] { _edit, _original })
        {
            state.Tags = state.Tags.Where(t => tagById.ContainsKey(t.Id)).ToList();
            foreach (var tag in state.Tags) tag.Name = tagById[tag.Id].Name;
        }

        UpdateAvailableTags(allTags);
    }

    private void UpdateAvailableTags(IEnumerable<Tag> allTags)
    {
        var assignedIds = _edit.Tags.Select(t => t.Id).ToHashSet();
        _availableTags = allTags.Where(t => !assignedIds.Contains(t.Id))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ResetState()
    {
        _loadGeneration++;
        _songId = -1;
        _playlistId = null;
        _playlistName = string.Empty;
        _syncId = null;
        _createdAt = default;
        _lastPlayedAt = null;
        _status = LoadStatus.Loading;
        _isSaving = false;
        _isResyncing = false;
        _edit = new EditState();
        _original = new EditState();
        _availableTags = new List<Tag>();
        _hoveredTagId = -1;
        _updateSongName = false;
        _filePathError = string.Empty;
        _saveError = string.Empty;
        _resyncMessage = string.Empty;
    }

    // ==================== Draw ====================

    public override void PreDraw()
    {
        // with unsaved changes, closing goes through Cancel (which asks)
        var dirty = IsDirty;
        ShowCloseButton = !dirty;
        RespectCloseHotkey = !dirty;
        WindowName = $"{Plugin.Name} Edit Song{(dirty ? " *" : "")}{WindowId}";
        base.PreDraw();
    }

    public override void Draw()
    {
        switch (_status)
        {
            case LoadStatus.Loading:
                ImUi.DrawColoredBanner("Loading...", Style.Colors.Violet);
                break;
            case LoadStatus.Failed:
                ImUi.DrawColoredBanner(Language.song_edit_load_failed, Style.Colors.Red);
                ImGui.Spacing();
                if (ImUi.ButtonStyled($"{Language.common_action_close}##SongEditClose", ImUiTone.Default, ImGuiHelpers.ScaledVector2(100, 0)))
                    IsOpen = false;
                break;
            default:
                DrawLoaded();
                break;
        }

        _dialog.Draw();
    }

    private void DrawLoaded()
    {
        HandleShortcuts();
        DrawHeader();

        var style = ImGui.GetStyle();
        var footerHeight = ImGui.GetFrameHeight() + style.ItemSpacing.Y * 2 + 1;
        if (!string.IsNullOrEmpty(_saveError))
            footerHeight += ImGui.GetTextLineHeightWithSpacing();

        using (var body = ImRaii.Child("##SongEditBody", new Vector2(-1, -footerHeight), false))
        {
            if (body)
            {
                DrawDetailsCard();
                DrawTagsCard();
                DrawFileCard();
                if (_playlistId.HasValue)
                    DrawPlaylistCard();
            }
        }

        DrawFooter();
    }

    private void HandleShortcuts()
    {
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || _dialog.IsOpen) return;
        if (ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.S) && IsDirty && !_isSaving)
            _ = SaveAsync();
    }

    /// <summary>Song name, a muted summary line and the file status on the right.</summary>
    private void DrawHeader()
    {
        var statusText = _edit.IsValid ? Language.song_edit_file_ok : Language.song_edit_file_missing;
        var statusTone = _edit.IsValid ? ImUiTone.Success : ImUiTone.Danger;
        // status badge: text + dot (CalcBadgeSize counts the icon slot, close enough to the dot)
        var statusWidth = ImUi.CalcBadgeSize(statusText, FontAwesomeIcon.Circle).X;

        // badge on the right of the first line, then the title in the space left of it
        var start = ImGui.GetCursorPos();
        ImGui.SetCursorPosX(ImGui.GetContentRegionMax().X - statusWidth);
        ImUi.StatusBadge(statusText, statusTone, _edit.IsValid ? null : _edit.FilePath);
        ImGui.SetCursorPos(start);

        var title = string.IsNullOrWhiteSpace(_edit.Name) ? Path.GetFileNameWithoutExtension(_edit.FilePath) : _edit.Name;
        using (ImRaii.TextWrapPos(ImGui.GetContentRegionMax().X - statusWidth - ImUi.IconGap))
            ImGui.TextWrapped(title);

        var summary = new List<string>();
        if (!string.IsNullOrWhiteSpace(_edit.Artist)) summary.Add(_edit.Artist);
        if (_edit.ReleaseYear > 0) summary.Add(_edit.ReleaseYear.ToString());
        summary.Add(_edit.Duration.GetDurationString());
        if (_syncId.HasValue) summary.Add($"#{_syncId}");
        ImUi.TextMuted(string.Join("  ·  ", summary));
        ImGui.Spacing();
    }

    private void DrawDetailsCard()
    {
        using var card = ImUi.Card(Language.song_edit_section_details, FontAwesomeIcon.Music);

        using var table = ImRaii.Table("##SongEditDetails", 2, ImGuiTableFlags.None);
        if (!table) return;
        ImGui.TableSetupColumn("##label", ImGuiTableColumnFlags.WidthFixed, 110 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("##value", ImGuiTableColumnFlags.WidthStretch);

        LabelRow(Language.common_label_name);
        ImGui.InputText("##EditSongName", ref _edit.Name, 256);

        LabelRow(Language.common_label_artist);
        ImGui.InputText("##EditSongArtist", ref _edit.Artist, 256);

        LabelRow(Language.common_label_year);
        ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("##EditSongYear", ref _edit.ReleaseYear, 1, 10, flags: ImGuiInputTextFlags.AutoSelectAll))
            _edit.ReleaseYear = Math.Clamp(_edit.ReleaseYear, 0, 9999);

        LabelRow(Language.common_label_rating);
        DrawRatingStars("##EditSongRating", ref _edit.Rating);

        LabelRow(Language.common_label_play_count);
        ImGui.SetNextItemWidth(140 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("##EditSongPlayCount", ref _edit.PlayCount, 1, 10, flags: ImGuiInputTextFlags.AutoSelectAll))
            _edit.PlayCount = Math.Max(0, _edit.PlayCount);
        if (_edit.PlayCount > 0)
        {
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Undo, "##ResetPlayCount", Language.song_edit_reset_play_count))
                _edit.PlayCount = 0;
        }

        LabelRow(Language.common_label_comments, alignToFrame: false);
        ImGui.InputTextMultiline("##EditSongComments", ref _edit.Comments, 1024, new Vector2(-1, 70 * ImGuiHelpers.GlobalScale));
    }

    /// <summary>Starts a details row: muted label, then the value cell with a full-width next item.</summary>
    private static void LabelRow(string label, bool alignToFrame = true)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (alignToFrame) ImGui.AlignTextToFramePadding();
        ImUi.TextMuted(label);
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
    }

    /// <summary>Five clickable stars; clicking the current rating clears it. Hover previews the new value.</summary>
    private static void DrawRatingStars(string id, ref int rating)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var iconSize = ImUi.CalcIconSize(FontAwesomeIcon.Star);
        var cell = new Vector2(iconSize.X + 6 * scale, ImGui.GetFrameHeight());
        var positions = new Vector2[5];
        var hovered = 0;

        for (var i = 1; i <= 5; i++)
        {
            if (i > 1) ImGui.SameLine(0, 0);
            positions[i - 1] = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"{id}{i}", cell))
                rating = rating == i ? 0 : i;
            if (ImGui.IsItemHovered())
            {
                hovered = i;
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
        }

        var drawList = ImGui.GetWindowDrawList();
        var shown = hovered > 0 ? hovered : rating;
        var starColor = ImUi.ToneColor(ImUiTone.Warning);
        for (var i = 1; i <= 5; i++)
        {
            var color = i <= shown
                ? ImUi.U32(starColor, hovered > 0 ? 0.75f : 1f)
                : ImUi.U32(ImUi.TextColor(0.22f));
            var pos = positions[i - 1] + new Vector2(3 * scale, (cell.Y - iconSize.Y) * 0.5f);
            ImUi.DrawIcon(drawList, FontAwesomeIcon.Star, pos, color);
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImUi.TextMuted(rating > 0 ? $"{rating}/5" : Language.song_edit_no_rating);
    }

    private void DrawTagsCard()
    {
        using var card = ImUi.Card(Language.common_label_tags, FontAwesomeIcon.Tags, trailing: _edit.Tags.Count.ToString());

        if (_edit.Tags.Count == 0)
        {
            ImUi.TextMuted(Language.playlist_song_edit_tags_none);
        }
        else
        {
            // chips that wrap; click removes
            var lineEnd = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var hoveredId = -1;
            Tag? removed = null;
            for (var i = 0; i < _edit.Tags.Count; i++)
            {
                var tag = _edit.Tags[i];
                var size = ImUi.CalcBadgeSize(tag.Name, FontAwesomeIcon.Times);
                if (i > 0)
                {
                    ImGui.SameLine(0, 4 * ImGuiHelpers.GlobalScale);
                    if (ImGui.GetCursorPosX() + size.X > lineEnd) ImGui.NewLine();
                }

                var tone = _hoveredTagId == tag.Id ? ImUiTone.Danger : ImUiTone.Primary;
                if (ImUi.Badge(tag.Name, tone, FontAwesomeIcon.Times, Language.common_action_remove))
                {
                    hoveredId = tag.Id;
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                }
                if (ImGui.IsItemClicked()) removed = tag;
            }
            _hoveredTagId = hoveredId;

            if (removed != null)
            {
                _edit.Tags.Remove(removed);
                _availableTags.Add(removed);
                _availableTags.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }
        }

        ImGui.Spacing();
        if (_availableTags.Count > 0)
        {
            var tagNames = _availableTags.Select(t => t.Name).ToList();
            var selectedTag = string.Empty;
            ImGui.SetNextItemWidth(-1);
            if (ImUi.SearchCombo("##EditSongAddTagCombo", tagNames, ref selectedTag, Language.song_edit_add_tag, maxVisible: 10))
            {
                var idx = tagNames.IndexOf(selectedTag);
                if (idx >= 0)
                {
                    _edit.Tags.Add(_availableTags[idx]);
                    _availableTags.RemoveAt(idx);
                }
            }
        }
        else if (_edit.Tags.Count > 0)
        {
            ImUi.TextMuted(Language.playlist_song_edit_tags_all_added);
        }
    }

    private void DrawFileCard()
    {
        using var card = ImUi.Card(Language.song_edit_section_file, FontAwesomeIcon.FileAudio);

        // path on one line, full path in the tooltip
        var fileName = Path.GetFileName(_edit.FilePath);
        ImUi.TextIcon(_edit.IsValid ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.ExclamationTriangle,
            _edit.IsValid ? ImUi.ToneColor(ImUiTone.Success) : ImUi.ToneColor(ImUiTone.Danger));
        ImGui.SameLine();
        ImGui.TextUnformatted(string.IsNullOrEmpty(fileName) ? "-" : fileName);
        ImUi.ToolTip(_edit.FilePath);
        ImUi.TextMuted(Path.GetDirectoryName(_edit.FilePath) ?? string.Empty);
        ImUi.ToolTip(_edit.FilePath);

        ImGui.Spacing();

        // actions
        if (ImUi.IconButtonStyled(FontAwesomeIcon.FolderOpen, ImUiTone.Primary, "##ChangeSongFilePath", Language.playlist_song_edit_change_path))
            _ = ChangeFilePathAsync();
        ImGui.SameLine();
        using (ImRaii.Disabled(!_edit.IsValid && !File.Exists(_edit.FilePath)))
        {
            if (ImUi.IconButton(FontAwesomeIcon.ExternalLinkAlt, "##RevealSongFile", Language.common_action_open_in_explorer))
                WindowsApi.OpenFileLocation(_edit.FilePath);
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Edit, "##OpenSongInEditor", Language.song_edit_open_in_editor))
                Windows.Get<MidiEditorWindow>().OpenFromFile(_edit.FilePath);
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(_isResyncing))
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.SyncAlt, ImUiTone.Info, "##ResyncSong", Language.song_edit_resync_tooltip))
                ImGui.OpenPopup(ResyncPopupId);
        }
        ImGui.SameLine();
        ImGui.Checkbox($"{Language.playlist_song_edit_update_name}##UpdateSongName", ref _updateSongName);
        ImUi.HelpMarker(Language.song_edit_update_name_help);

        DrawResyncPopup();

        if (!string.IsNullOrEmpty(_filePathError))
            ImGui.TextColored(Style.Colors.Red, _filePathError);
        if (!string.IsNullOrEmpty(_resyncMessage))
            ImGui.TextColored(Style.Colors.GrassGreen, _resyncMessage);

        ImGui.Spacing();

        // file info
        using var table = ImRaii.Table("##SongEditFileInfo", 2, ImGuiTableFlags.None);
        if (!table) return;
        ImGui.TableSetupColumn("##label", ImGuiTableColumnFlags.WidthFixed, 110 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("##value", ImGuiTableColumnFlags.WidthStretch);

        InfoRow(Language.common_label_duration, _edit.Duration.GetDurationString());
        InfoRow(Language.playlist_col_file_modified, FormatDate(_edit.FileLastModifiedAt));
        InfoRow(Language.playlist_col_song_created, FormatDate(_createdAt));
        InfoRow(Language.playlist_col_last_played, _lastPlayedAt.HasValue ? FormatDate(_lastPlayedAt.Value) : Language.song_edit_never);
    }

    private static void InfoRow(string label, string value)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImUi.TextMuted(label);
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(value);
    }

    private static string FormatDate(DateTime date) =>
        date == default ? "-" : (date.Kind == DateTimeKind.Utc ? date.ToLocalTime() : date).ToString("g");

    private void DrawResyncPopup()
    {
        using var popup = ImRaii.Popup(ResyncPopupId);
        if (!popup) return;

        ImGui.TextUnformatted(Language.song_edit_resync);
        ImGui.Separator();

        ImGui.TextColored(Style.Colors.GrassGreen, Language.songs_popup_sync_always_updated);
        ImGui.BulletText(Language.common_label_duration);
        ImGui.BulletText(Language.playlist_col_file_modified);
        if (Config.UseSyncByFileId)
            ImGui.BulletText(Language.songs_popup_sync_file_id_recovery);

        ImGui.Spacing();
        ImGui.TextColored(Style.Colors.Violet, Language.songs_popup_sync_extract_label);
        ImGui.Checkbox($"{Language.songs_popup_sync_field_song_name}##ResyncName", ref _resyncName);
        ImGui.Checkbox($"{Language.common_label_artist}##ResyncArtist", ref _resyncArtist);
        ImGui.Checkbox($"{Language.songs_popup_sync_field_year}##ResyncYear", ref _resyncYear);
        ImGui.Checkbox($"{Language.common_label_rating}##ResyncRating", ref _resyncRating);
        ImGui.Checkbox($"{Language.common_label_comments}##ResyncComments", ref _resyncComments);
        ImGui.Checkbox($"{Language.common_label_tags}##ResyncTags", ref _resyncTags);

        ImGui.Spacing();
        ImUi.TextMuted(Language.song_edit_resync_review_hint);
        ImGui.Spacing();

        if (ImUi.ButtonStyled($"{Language.songs_popup_sync_confirm}##ResyncConfirm", ImUiTone.Success))
        {
            _ = ResyncAsync();
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button($"{Language.common_action_cancel}##ResyncCancel"))
            ImGui.CloseCurrentPopup();
    }

    private void DrawPlaylistCard()
    {
        using var card = ImUi.Card(string.Format(Language.song_edit_in_playlist, _playlistName), FontAwesomeIcon.ListUl, ImUiTone.Info);

        ImUi.Toggle($"{Language.common_label_played}##EditSongIsPlayed", ref _edit.IsPlayed);

        ImUi.TextMuted($"{Language.playlist_song_edit_added_at} {FormatDate(_edit.AddedAt)}");
        ImGui.Spacing();
        ImUi.TextIcon(FontAwesomeIcon.InfoCircle, ImUi.MutedTextColor);
        ImGui.SameLine();
        ImUi.TextMuted(Language.song_edit_global_hint);
    }

    private void DrawFooter()
    {
        ImGui.Separator();

        if (!string.IsNullOrEmpty(_saveError))
            ImGui.TextColored(Style.Colors.Red, _saveError);

        var buttonSize = ImGuiHelpers.ScaledVector2(100, 0);
        var spacing = ImGui.GetStyle().ItemSpacing.X;

        if (IsDirty)
        {
            ImGui.AlignTextToFramePadding();
            ImUi.TextMuted(Language.song_edit_unsaved_hint);
            ImGui.SameLine();
        }

        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - buttonSize.X * 2 - spacing));

        using (ImRaii.Disabled(!IsDirty || _isSaving))
        {
            if (ImUi.ButtonStyled($"{Language.common_action_save}##EditSongSave", ImUiTone.Success, buttonSize))
                _ = SaveAsync();
        }
        if (IsDirty) ImUi.ToolTip("Ctrl+S");

        ImGui.SameLine();

        if (ImUi.ButtonStyled($"{Language.common_action_cancel}##EditSongCancel", ImUiTone.Default, buttonSize))
        {
            if (IsDirty)
                _dialog.Confirm(Language.song_edit_unsaved_title, Language.song_edit_unsaved_message,
                    Language.song_edit_discard, () => IsOpen = false);
            else
                IsOpen = false;
        }
    }

    // ==================== Actions ====================

    private async Task ChangeFilePathAsync()
    {
        var generation = _loadGeneration;
        var newFilePath = await _importHelper.GetMidiFilePathAsync(Path.GetDirectoryName(_edit.FilePath));

        if (generation != _loadGeneration || string.IsNullOrWhiteSpace(newFilePath) || newFilePath == _edit.FilePath)
            return;

        var existing = await _database.SongRepository.GetByFilePathAsync(newFilePath);
        if (existing != null && existing.Id != _songId)
        {
            _filePathError = string.Format(Language.song_edit_file_already_registered, existing.Name);
            return;
        }

        _filePathError = string.Empty;
        _resyncMessage = string.Empty;
        _edit.FilePath = newFilePath;
        _edit.IsValid = File.Exists(newFilePath);
        _edit.FileLastModifiedAt = _edit.IsValid ? File.GetLastWriteTime(newFilePath) : default;

        if (_updateSongName)
        {
            var midiName = _database.MidiFileService.ExtractSongNameFromMidi(newFilePath);
            var metadata = SongMetadataExtractor.Extract(midiName, Config.ExtractionRules, filePath: newFilePath);
            _edit.Name = metadata.SongName ?? midiName ?? Path.GetFileNameWithoutExtension(newFilePath);
        }

        var duration = await _database.MidiFileService.CalculateDurationFromFileAsync(newFilePath);
        if (generation == _loadGeneration)
            _edit.Duration = duration;
    }

    /// <summary>
    /// Re-reads the file into the edit state (not saved): file data always, plus the chosen fields
    /// extracted from the file name. Same rules as the Song Collection sync.
    /// </summary>
    private async Task ResyncAsync()
    {
        var generation = _loadGeneration;
        _isResyncing = true;
        _resyncMessage = string.Empty;
        _filePathError = string.Empty;
        try
        {
            var fields = new HashSet<ExtractionField>();
            if (_resyncName) fields.Add(ExtractionField.SongName);
            if (_resyncArtist) fields.Add(ExtractionField.Artist);
            if (_resyncYear) fields.Add(ExtractionField.ReleaseYear);
            if (_resyncRating) fields.Add(ExtractionField.Rating);
            if (_resyncComments) fields.Add(ExtractionField.Comments);

            // work on a detached copy: nothing is written until Save
            var song = new Song
            {
                Id = _songId,
                SyncId = _syncId,
                Name = _edit.Name,
                Artist = _edit.Artist,
                ReleaseYear = _edit.ReleaseYear,
                Rating = _edit.Rating,
                Comments = _edit.Comments,
                FilePath = _edit.FilePath,
                Duration = _edit.Duration,
                IsValid = _edit.IsValid,
                FileLastModifiedAt = _edit.FileLastModifiedAt,
            };

            var changed = await PlaylistManager.ComputeSyncSongFileDataAsync(song, fields, Config.ExtractionRules);

            var addedTags = new List<Tag>();
            if (_resyncTags && song.IsValid)
            {
                var allTags = await _database.TagService.GetAllAsync();
                var tagContext = TagMappingContext.Create(allTags, Config.TagMappings);
                var cleanName = SongFileOperationHelper.CleanNameFromSyncId(Path.GetFileNameWithoutExtension(song.FilePath));
                var metadata = SongMetadataExtractor.Extract(cleanName, Config.ExtractionRules, tagContext, song.FilePath);

                foreach (var tagName in metadata.Tags.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (_edit.Tags.Any(t => string.Equals(t.Name, tagName, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var tag = await _database.TagService.CreateOrGetAsync(tagName);
                    if (tag != null) addedTags.Add(tag);
                }
            }

            if (generation != _loadGeneration) return;

            _edit.Name = song.Name;
            _edit.Artist = song.Artist;
            _edit.ReleaseYear = song.ReleaseYear;
            _edit.Rating = song.Rating;
            _edit.Comments = song.Comments;
            _edit.FilePath = song.FilePath;
            _edit.Duration = song.Duration;
            _edit.IsValid = song.IsValid;
            _edit.FileLastModifiedAt = song.FileLastModifiedAt;

            if (addedTags.Count > 0)
            {
                _edit.Tags.AddRange(addedTags);
                UpdateAvailableTags(await _database.TagService.GetAllAsync());
            }

            _resyncMessage = changed || addedTags.Count > 0 ? Language.song_edit_resync_done : Language.song_edit_resync_nochange;
            if (!song.IsValid)
                _filePathError = Language.song_edit_file_missing;
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, "[SongEditWindow] Error resyncing song");
            if (generation == _loadGeneration) _filePathError = Language.song_edit_save_failed;
        }
        finally
        {
            if (generation == _loadGeneration) _isResyncing = false;
        }
    }

    private async Task SaveAsync()
    {
        var generation = _loadGeneration;
        _isSaving = true;
        _saveError = string.Empty;
        try
        {
            var song = await _database.SongService.GetByIdAsync(_songId);
            if (song == null)
            {
                _saveError = Language.song_edit_load_failed;
                return;
            }

            song.Name = _edit.Name;
            song.Artist = _edit.Artist;
            song.ReleaseYear = _edit.ReleaseYear;
            song.Rating = _edit.Rating;
            song.PlayCount = _edit.PlayCount;
            song.FilePath = _edit.FilePath;
            song.Duration = _edit.Duration;
            song.Comments = _edit.Comments;
            song.Tags = _edit.Tags.ToList();
            song.UpdatedAt = DateTime.UtcNow;

            await _database.SongService.UpdateAsync(song);

            // Sync file metadata (IsValid, FileLastModifiedAt, Duration) from disk
            await PlaylistManager.SyncSongFileDataAsync(song);

            // through the manager: the current playlist's in-memory flag and the other clients follow
            if (_playlistId is { } playlistId && _edit.IsPlayed != _original.IsPlayed)
                await PlaylistManager.SetPlaylistSongPlayedAsync(playlistId, _songId, _edit.IsPlayed);

            DalamudApi.PluginLog.Information($"[SongEditWindow] Saved changes for song {_songId}");
            // the open windows and the current playlist follow through DatabaseAccessor.Changed

            if (generation == _loadGeneration)
                IsOpen = false;
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Error(ex, "[SongEditWindow] Error saving changes");
            _saveError = Language.song_edit_save_failed;
        }
        finally
        {
            if (generation == _loadGeneration)
                _isSaving = false;
        }
    }
}
