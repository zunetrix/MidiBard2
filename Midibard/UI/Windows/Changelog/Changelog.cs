namespace MidiBard;

/// <summary>
/// What's new, newest first. Add an entry at the top for each update that users should hear about: the window opens
/// once per entry (on login), until the user ticks "don't show again" (<see cref="Configuration.LastSeenChangelogVersion"/>).
/// Keep it to the new features a player notices; refactors and internal changes stay out.
/// </summary>
internal static class Changelog
{
    internal sealed record Entry(string Version, string Date, string[] Added, string[] Changed, string[] Removed);

    public static readonly Entry[] Entries =
    [
        new("1.15.0.209", "2026-12-30",
            Added:
            [
                "Track list (solo): pick the instrument of each track. The choice is for the loaded song only; right click goes back to automatic.",
                "Music controls: \"Switch instrument during the song (solo)\". When you play alone, the instrument changes in the rests of the song without stopping it, by track or by the MIDI program changes. Off by default.",
                "Track visualization: now looks and works like the Midi Editor's piano roll, with zoom buttons, a time scrollbar and the same wheel and drag. It fits the playable C3-C6 range, outlines the notes outside of it, shows program changes, can put one track in front with the others as ghost notes, and remembers its options.",
            ],
            Changed:
            [
                "Main window: Tracks, Ensemble, Song requests and Music controls are now buttons. Click to show or hide a view, right click to open it in its own window.",
                "Settings: one setting per row, with the name on the left and the control on the right. Music controls and the Song requests options follow the same layout.",
                "Live Perform opens from the main window's More options menu.",
            ],
            Removed:
            [
                "Track list (solo): the guitar tone buttons. Pick the guitar with the tone you want as the track's instrument.",
            ]),
        new("1.15.0.206", "2026-12-24",
            Added:
            [
                "Midi Editor: the inspector has Transpose buttons (-12, -1, +1, +12) that move all the notes of the track.",
            ],
            Changed:
            [
                "Midi Editor: the inspector's Octave buttons write the octave right after the instrument name (\"Saxophone +1 a\", not \"Saxophone a +1\").",
            ],
            Removed: []),
        new("1.15.0.204", "2026-12-23",
            Added:
            [
                "Play on Multiple Devices: the party leader now controls the tracks of the other computers. Set up the ensemble panel and click Update Instruments: each bard gets its tracks, instrument, transpose and guitar tones through party chat.",
                "Ensemble: the Update Instruments button turns green when a track change is waiting for it, on one computer or several.",
                "Play on Multiple Devices: any party member can change the song for everyone, except while an ensemble runs. Next, Previous and the ensemble playlist now change it on the other computers too.",
                "Play on Multiple Devices: the playlists no longer need the same order, only the same file names. A computer that does not have the song shows a notice.",
            ],
            Changed:
            [
                "Party chat commands now start with \"mb\" (/p mb load 2, /p mb close), so normal conversation never runs one. Except for changing the song and starting the ensemble, only the party leader is obeyed. Update every computer: older versions do not understand the new commands.",
                "Some party commands have new names: switchto is now mb load, startensemble and stopensemble are mb ensemble start and mb ensemble stop, and reloadplaylist is mb playlist reload.",
            ],
            Removed:
            [
                "Play on Multiple Devices: \"Use party chat for playlist sync\" and its commands to move and remove songs. Each computer keeps its own playlist.",
            ]),
        new("1.15.0.197", "2026-12-19",
            Added:
            [
                "Midi Editor: new layout. Each track row shows a preview of the whole song, the piano roll focuses on one track (the others show as ghost notes) and fits the playable C3-C6 range, and an inspector edits the track's instrument, octave and name.",
                "Midi Editor: mouse tools for the piano roll (pencil, eraser and more) on the left and right buttons, plus wheel shortcuts to scroll and zoom.",
                "Song requests: guests without a nickname get a generated name such as \"Sleepy Chocobo #A3F2\". You can edit the word lists in the Song Requests settings (Guest names).",
            ],
            Changed: [],
            Removed: []),
        new("1.15.0.196", "2026-12-17",
            Added:
            [
                "Library: playlists and the song collection are now one window. Song Collection is at the top of the left panel, above your playlists, and the menus and buttons follow what you select.",
                "Library: chips next to the name show the song count, how many were played and the total duration (and your selection in the song collection).",
                "Main window: Lyrics Editor in the … menu, below Midi Editor.",
            ],
            Changed:
            [
                "Main window: the Playlist Editor and Song Collection buttons are now a single Library button.",
                "Settings > Remote control: the help of the server and tunnel options shows their slash commands.",
            ],
            Removed: []),
        new("1.15.0.194", "2026-12-15",
            Added:
            [
                "Commands: /midibard remote [on|off] turns the remote control server on or off, and /midibard tunnel [on|off] does the same for the tunnel (it starts the server too). With no argument they toggle, so they work in macros.",
            ],
            Changed: [],
            Removed: []),
        new("1.15.0.193", "2026-12-13",
            Added:
            [
                "Seasonal animations: the main window and the settings now celebrate with you.",
                "Main window: one view button at the end of the play row opens a menu with Tracks, Ensemble, Song requests and Music controls. The pop-out button next to each one opens that view in its own window, so you can put it wherever you like.",
            ],
            Changed:
            [
                "Party leader: Solo and Ensemble are now two entries of the view menu. No more clicking the Tracks button twice and guessing.",
                "Ensemble: the config button shows where the track assignment came from (JSON, default performer, rules or track status), and its menu has icons and short names, including a reset for the default performer.",
                "Music controls: the play speed box is wide enough for the bpm.",
                "Song requests: a shorter notice when a queue is restored from the last session.",
            ],
            Removed:
            [
                "The song requests button above the playlist: the queue is in the view menu now.",
            ]),
        new("1.15.0.191", "2026-12-13",
            Added:
            [
                "Song requests: \"Play only requests\" moved to the Settings tab, next to \"Pause the queue\", with an explanation of what a paused queue does.",
            ],
            Changed:
            [
                "Song requests: Pause queue is the switch between automatic and manual requests. Running, requests start on their own and play after every song; paused, nothing starts on its own and you load requests by hand. The request page no longer shows the pause, it only hides the start times.",
                "Ensemble: without ensemble play mode the song plays once and stops, whatever the play mode; song requests still play next while the queue runs.",
            ],
            Removed:
            [
                "Song requests: the Auto-play option (replaced by Pause queue).",
            ]),
        new("1.15.0.190", "2026-12-13",
            Added: [],
            Changed:
            [
                "Lyrics editor: who posts each line is picked from a searchable multi-select list (party and configured characters).",
            ],
            Removed: []),
        new("1.15.0.189", "2026-12-13",
            Added:
            [
                "MIDI editor: Track > Standardize Selected Track Names renames tracks to the instrument's standard name (Clean → ElectricGuitarClean, Bass Drum → BassDrum, Sax → Saxophone), keeping the octave modifier.",
            ],
            Changed:
            [
                "Party features (multiple devices, chat playlist sync, ensemble, song requests) also work in cross-world parties, and react to party changes right away.",
            ],
            Removed: []),
        new("1.15.0.188", "2026-12-10",
            Added:
            [
                "Song requests: queue order (arrival, one per person per round, random), pause the queue, votes to play a request next, pin requests, people can reorder their own requests; the queue is restored after a reload, keep it or start a new one.",
                "Settings > Performance > Track names: add your own names for each instrument (BassDrums, Kick, Sax...), copy the default names, and add the Japanese, German, French or Chinese names in one click.",
                "Track names in your client's language (German, Japanese...) switch the instrument too.",
            ],
            Changed:
            [
                "Music controls tab: redesigned in cards (playback, instrument, notes, lyrics, MIDI input), with the most used options from the settings.",
                "Song requests: Show on the request page is now above the location and turns off when the plugin reloads.",
                "MIDI Maps: GM programs and drum notes are picked from searchable lists; the window is faster.",
            ],
            Removed:
            [
                "Instrument name reference window: replaced by Settings > Performance > Track names.",
            ]),
        new("1.15.0.187", "2026-12-09",
            Added:
            [
                "Ensemble track list: the performer combo is searchable, type to filter the party members.",
            ],
            Changed:
            [
                "Track lists: Check all / Uncheck all moved from the first row to the right-click menu of any track.",
                "Track tooltip: the track name as a title, then notes, range, duration and programs side by side.",
                "Instruments from track names match whole words (Bass Drum, BassDrum, bassdrum-1); names like Harpsichord no longer pick the harp, and +12 or Violin 1-2 no longer transpose (the octave modifier is +1, -2...).",
            ],
            Removed: []),
        new("1.15.0.186", "2026-12-08",
            Added:
            [
                "Post song to chat: {Requester} in the template adds who requested the song, e.g. ♪ {SongName} ♪[[ requested by {Requester}]].",
                "Song name templates (post song and playlist names): text in [[ ]] shows only when its tokens have a value, e.g. [[{Artist} - ]]{SongName} drops the \" - \" for songs without artist.",
            ],
            Changed:
            [
                "Post song to chat works for every song of an ensemble with song requests or ensemble play mode, not only the first; the playlist's Send song to chat also works while paused.",
            ],
            Removed: []),
        new("1.15.0.183", "2026-12-08",
            Added:
            [
                "Song collection and playlist tables: the Tags filter picks several tags at once and shows the songs that have all of them.",
            ],
            Changed:
            [
                "Ensemble settings: link members from the Linked members combo in each member's row; the members table has column headers.",
            ],
            Removed: []),
        new("1.15.0.182", "2026-12-08",
            Added:
            [
                "Song Requests: a Cooldowns tab lists the songs that played recently, with a reset per song or for all.",
                "Song Requests: ban someone from requesting songs, from the queue's right-click menu or the Connected Clients list; unban from the banned list in the Remote Control settings.",
                "MIDI editor: hide or show a track and every track below it from the track's right-click menu.",
            ],
            Changed: [],
            Removed: []),
        new("1.15.0.180", "2026-12-07",
            Added:
            [
                "Song Requests window: see the request queue, play or load a request, drag to reorder and remove; its settings tab holds the limits and the location.",
                "Tunnel: pick the tunnel executable with the folder button, and stop a tunnel started outside the plugin (e.g. from a terminal).",
            ],
            Changed:
            [
                "Tunnel presets fill in the executable's full path when the game cannot find it, and warn when it is not installed.",
                "Game settings per character: the card starts closed and shows which characters have exceptions.",
                "Ensemble settings: the pre-ready check delay sits under its checkbox in the Instruments card.",
            ],
            Removed: []),
        new("1.15.0.178", "2026-12-07",
            Added:
            [
                "Edit Song: one window for the song collection and the playlists, with a new layout: star rating, tag chips, file status and details, open the file's folder or the MIDI editor.",
                "Edit Song: Resync from file re-reads the duration and re-extracts the name, artist, tags and more from the file name; review the result before saving.",
                "Edit Song: unsaved changes are kept until you save (Ctrl+S) or discard them.",
                "Game settings per character: turn the FPS, inactive FPS, object limit and AFK options on or off for a single character (Ensemble settings > Game Settings Optimization).",
                "/mb as a short /midibard; /midibard show and /midibard hide open or close the main window instead of toggling it.",
            ],
            Changed:
            [
                "The song, playlist and tag windows refresh by themselves when something changes elsewhere.",
                "Game settings changed for a performance are restored even if the option was turned off meanwhile or the plugin reloaded.",
            ],
            Removed: []),
        new("1.15.0.175", "2026-12-06",
            Added:
            [
                "Playlist song names from a template of the song's fields, e.g. {SongName} - {Artist} (Settings > Interface > Lists). The search finds songs by file name and by the shown name.",
                "Import rules: export and import them through the clipboard, also between plugin builds; match a rule against the file name, its folder or the full path; search the rules list.",
                "Tag mappings: turn values found by Tags rules into your existing tags, and choose what happens to values with no mapping.",
                "Tags window: song count per tag, sorting, merge tags (renaming onto an existing tag merges them), delete unused tags.",
                "Temp playlist mode: switch to the temp playlist and back.",
                "Instrument names reference as a table: number, icon, default name, accepted names and copy buttons.",
                "Music controls: song delay and default instrument.",
                "One track list for solo and ensemble; the party leader can switch it to solo.",
                "Rebuilt lyrics editor.",
                "The song resumes after switching instrument.",
                "Play on multiple devices: its own settings card with a party command panel; arm heartbeat sync through chat.",
                "Default performer: search the performer to add.",
                "Slash Commands settings page listing every command.",
                "Improved backups.",
                "This What's new window. Open it again with /midibard changelog or from Settings > About.",
            ],
            Changed: [],
            Removed: []),
    ];

    public static Entry Latest => Entries[0];

    public static bool HasUnseen(Configuration config) => config.LastSeenChangelogVersion != Latest.Version;
}
