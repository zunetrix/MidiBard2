using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;

using MidiBard.Ipc;
using MidiBard.Resources;
using MidiBard.Util.Lyrics;

namespace MidiBard;

internal sealed class ChatLyricsSettingsWidget : Widget
{
    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }

    public ChatLyricsSettingsWidget(Configuration config, IpcProvider ipcProvider)
    {
        Config = config;
        IpcProvider = ipcProvider;
    }

    public override void Draw()
    {
        DrawPostSongOptions();
        ImGui.Spacing();
        DrawLyricsOptions();
    }

    private void DrawPostSongOptions()
    {
        using var card = ImUi.CollapsibleCard(Language.setting_chat_post_song_header, FontAwesomeIcon.Share);
        if (card.Open)
        {
            if (ImUi.SettingToggle(Language.setting_chat_auto_send_song_name, ref Config.PostSong.Enabled))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingFloat(Language.setting_perf_post_song_delay, ref Config.PostSong.DelayBeforeSend, 0f, 30f, 0f, 1f, "%.2f s"))
                IpcProvider.SyncAllSettings();

            using (ImUi.SettingRow(Language.setting_chat_song_name_chat_target))
            {
                if (OutputChannelCombo.Draw("##PostSongChatTarget", ref Config.PostSong.ChatTarget))
                    IpcProvider.SyncAllSettings();
            }

            if (ImUi.SettingEnum(Language.setting_perf_post_song_mode, ref Config.PostSong.Mode,
                    [Language.setting_perf_post_song_mode_db_template, Language.setting_perf_post_song_mode_file_name],
                    toolTips: [Language.setting_perf_post_song_mode_db_template_tooltip, Language.setting_perf_post_song_mode_file_name_tooltip]))
                IpcProvider.SyncAllSettings();

            if (Config.PostSong.Mode == PostSongMode.DatabaseTemplate)
                DrawPostSongTemplateMode();
            else
                DrawPostSongRegexMode();

            ImGui.Spacing();
            ImUi.SectionLabel(Language.setting_chat_sanitize_song_name);

            if (ImUi.SettingTextWide(Language.common_label_find, ref Config.PostSong.FindRegex, 1000, help: """
                    Enter expression to replace unwanted characters

                    Example file name:
                        Taylor_Swift - Shake_It_Off

                    Find all underscore:
                        _
                    """))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingTextWide(Language.common_label_replace_by, ref Config.PostSong.Replacement, 1000, help: """
                    Example:
                        Replace all found characters by another one like blank space

                    Result in:
                        Taylor Swift - Shake It Off
                    """))
                IpcProvider.SyncAllSettings();
        }
    }

    private void DrawPostSongTemplateMode()
    {
        if (ImUi.SettingTextWide(Language.common_template_label, ref Config.PostSong.Template, 1000, "{SongName}", """
            Build the chat message from a template using {Token} placeholders filled
            from the song's database fields.

            Available tokens:
                {SongName}   - song name
                {Artist}     - artist
                {Year}       - release year
                {Duration}   - duration (m:ss)
                {Comments}   - comments
                {Tag[0]}     - first tag
                {Tag[1]}     - second tag  (and so on)
                {Requester}  - who requested the song (song requests)

            Optional part: text in [[ ]] is sent only when every token inside it
            has a value (no artist, not a requested song...).

            Examples:
                Template:  ♪ {SongName} - {Artist} ♪
                Display:   ♪ Bohemian Rhapsody - Queen ♪

                Template:  ♪ [[{Artist} - ]]{SongName} ♪[[ requested by {Requester}]]
                Request:   ♪ Queen - Bohemian Rhapsody ♪ requested by Aaa
                Playlist:  ♪ Queen - Bohemian Rhapsody ♪
                No artist: ♪ Bohemian Rhapsody ♪
            """))
            IpcProvider.SyncAllSettings();
    }

    private void DrawPostSongRegexMode()
    {
        ImGui.Spacing();
        ImUi.SectionLabel(Language.setting_chat_regex_output_format);

        if (ImUi.SettingTextWide(Language.setting_chat_capture_regex, ref Config.PostSong.CaptureRegex, 1000, help: """
            Use this to capture information from file name to post into chat

                Example file naming pattern:
                    Artist - Song Name.mid
                    Taylor Swift - Shake It Off.mid
                Regex:
                    ^(.*?) - (.*?)

                This captures 2 groups:
                $1 => artist name (Taylor Swift)
                $2 => song name (Shake It Off)

            All files must follow same pattern to it work, if you have variations you need add these variations to the expression to it work properly
                Example:
                    Taylor Swift - Shake It Off (trio).mid
                    Taylor Swift - Shake It Off (duo).mid
                    Taylor Swift - Shake It Off (quartet).mid

                Regex need to be adjusted to:
                    ^(.*?) - (.*?)(?:\(.*)?$

            This will capture artist and song name and ignore anything after first parentesis (

            The easiest way to build this expression is to ask an AI, send your song naming pattern with examples and ask it to generate a regex to capture the parts you want.
            """))
            IpcProvider.SyncAllSettings();

        if (ImUi.SettingTextWide(Language.setting_chat_output_format, ref Config.PostSong.OutputFormat, 1000, "♪ Artist: $1 - Song: $2 ♪", """
            Define the output format for the captured information from the file name.
            Captured parts are represented by $1 $2 $3 etc and this is where song info will be placed and you may insert any text between it

            Examples:
                Format:  $1 - $2
                Display: Artist - Song Name

                Format:  Now playing: ♪ $1 - $2 ♪
                Display: Now playing: ♪ Artist - Song Name ♪

                Format:  $2
                Display: Song Name
            """))
            IpcProvider.SyncAllSettings();

        ImGui.Spacing();

        if (ImUi.IconButton(FontAwesomeIcon.Asterisk, "##chatLyricsCopyRegexExample", "Copy regex example for pattern: Arist - Song Name"))
        {
            ImGui.SetClipboardText("^(.*?) - (.*?)");
            DalamudApi.ShowNotification("Copied to clipboard", NotificationType.Info, 5000);
        }

        ImGui.SameLine();

        if (ImUi.IconButton(FontAwesomeIcon.Comment, "##chatLyricsCopyAIPromptExample", "Copy AI prompt example"))
        {
            ImGui.SetClipboardText("""
            Provide only the regular expression (no explanation) that captures the artist and the song name into separate groups, following this pattern:
                Artist - Song Name
                Examples:
                Queen - Bohemian Rhapsody
                Nirvana - Smells Like Teen Spirit
                Adele - Rolling in the Deep
                Michael Jackson - Billie Jean
                Coldplay - Viva La Vida
            In some cases, the song name may be followed by extra information in parentheses (e.g., "(solo)", "(quartet)", "(octet) 2008"). This extra part should be ignored completely-it must not be included in the song name group.

            Examples to ignore the extra info:
                The Beatles - Let It Be (solo)
                Radiohead - Creep (quartet)
                Beyoncé - Halo (octet) 2008
            """);
            DalamudApi.ShowNotification("Copied to clipboard", NotificationType.Info, 5000);
        }

        ImGui.SameLine();

        if (ImUi.IconButton(FontAwesomeIcon.Bookmark, "##chatLyricsRegexTestWebsite", "Open regex test website"))
        {
            WindowsApi.OpenUrl("https://regex101.com/");
        }
    }

    private void DrawLyricsOptions()
    {
        using var card = ImUi.CollapsibleCard(Language.setting_chat_lyrics_header, FontAwesomeIcon.Microphone);
        if (card.Open)
        {
            if (ImUi.SettingToggle(Language.setting_chat_play_lyrics, ref Config.playLyrics, Language.setting_chat_lyrics_display_tooltip))
                IpcProvider.SyncAllSettings();

            using (ImUi.SettingRow(Language.setting_chat_lyrics_chat_target))
            {
                if (OutputChannelCombo.Draw("##chatLyricsLyricsChatTarget", ref Config.LyricsChatTarget))
                    IpcProvider.SyncAllSettings();
            }

            ImGui.Spacing();
            if (ImGui.Button(Language.setting_chat_export_lrc_template))
            {
                Lyrics.ExportLrcTemplate(Config.defaultPerformerFolder + $@"\LyricsTemplateExample.lrc");
                WindowsApi.OpenFolder(Config.defaultPerformerFolder);
                DalamudApi.ShowNotification("Lrc template exported", NotificationType.Success, 5000);
            }
        }
    }
}
