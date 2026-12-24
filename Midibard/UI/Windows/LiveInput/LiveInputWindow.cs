using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;

using MidiBard.Control;
using MidiBard.Extensions.DryWetMidi;
using MidiBard.LiveInput;
using MidiBard.Managers;
using MidiBard.Structs;
using MidiBard.Util;

using ZuneCommon.Peers;

namespace MidiBard;

/// <summary>
/// Live input: the source (MIDI device or debug sources), the routing presets (which character plays which channels
/// and notes, with which instrument), the session (solo or ensemble), and the debug stats. See docs/live-input-plan.md.
/// </summary>
internal sealed class LiveInputWindow : ThemedWindow, IDisposable
{
    private readonly Configuration _config;
    private readonly LiveInputService _live;
    private readonly InputDeviceManager _devices;
    private readonly PeerNetwork _peers;
    private readonly EnsembleTiming _timing;
    private readonly FileDialogService _fileDialog;

    // slot colors (zones on the keyboard, lights)
    private static readonly Vector4[] SlotColors =
    [
        new(0.36f, 0.62f, 1f, 1f),
        new(1f, 0.55f, 0.25f, 1f),
        new(0.4f, 0.85f, 0.45f, 1f),
        new(0.85f, 0.45f, 0.9f, 1f),
        new(1f, 0.85f, 0.3f, 1f),
        new(0.3f, 0.85f, 0.85f, 1f),
        new(1f, 0.4f, 0.5f, 1f),
        new(0.7f, 0.7f, 0.7f, 1f),
    ];

    // visual keyboard: A0..C8
    private const int KeyboardLow = 21;
    private const int KeyboardHigh = 108;

    private string _renameBuffer = string.Empty;
    private bool _renaming;
    private int _virtualChannel;
    private int _virtualHeldNote = -1;
    private bool _computerKeyboard;
    private int _computerOctave = 4;
    // key held -> the note it plays (the octave can change while it is held)
    private readonly Dictionary<int, int> _computerHeld = new();
    // the computer keyboard's keys, read before the game and kept from it while this window has the focus
    private readonly GameKeyCapture _keys = new(DalamudApi.Framework, DalamudApi.KeyState);
    private (int Slot, bool IsMin, long Count)? _learn;
    private string _filePath = string.Empty;
    private double _saveDueMs;
    // the key being assigned in the computer keyboard popup
    private int _assignKeyVk;

    private const string ComputerKeysPopupId = "Computer keyboard keys##LiveComputerKeys";
    private const string AssignKeyPopupId = "##LiveAssignKey";

    /// <summary>The keys of the computer keyboard (the configured ones, or the default layout).</summary>
    private IReadOnlyList<LiveComputerKey> ComputerKeys => _config.LiveComputerKeys ?? LiveComputerKeyboard.DefaultKeys;

    public LiveInputWindow(Configuration config, LiveInputService live, InputDeviceManager devices, PeerNetwork peers, EnsembleTiming timing, FileDialogService fileDialog)
        : base($"{Plugin.Name} Live Input###LiveInputWindow")
    {
        _config = config;
        _live = live;
        _devices = devices;
        _peers = peers;
        _timing = timing;
        _fileDialog = fileDialog;

        Size = ImGuiHelpers.ScaledVector2(820, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = ImGuiHelpers.ScaledVector2(620, 360) };
        _keys.KeyChanged += OnComputerKey;
    }

    public override void OnClose()
    {
        FlushSave(now: true);
        ReleaseVirtualNotes();
        base.OnClose();
    }

    public void Dispose()
    {
        _keys.KeyChanged -= OnComputerKey;
        _keys.Dispose();
    }

    public override void Draw()
    {
        var preset = EnsurePreset();

        // what is played first (keyboard, session state and buttons), then the setup cards, which fold
        DrawKeyboard(preset);
        ImGui.Spacing();

        DrawStatus();
        ImGui.Spacing();

        DrawSessionButtons(preset);
        ImGui.Spacing();

        var routingOpen = _config.LiveRoutingCardOpen;
        using (var card = ImUi.CollapsibleCard("Routing###LiveRoutingCard", ref routingOpen, FontAwesomeIcon.Random,
                   trailing: routingOpen ? null : preset.Name))
        {
            if (card.Open)
            {
                DrawPresetBar(ref preset);
                ImGui.Spacing();
                DrawSlotsTable(preset);
            }
        }
        SaveLayout(ref _config.LiveRoutingCardOpen, routingOpen);
        ImGui.Spacing();

        var sourceOpen = _config.LiveSourceCardOpen;
        using (var card = ImUi.CollapsibleCard("Source###LiveSourceCard", ref sourceOpen, FontAwesomeIcon.Plug))
        {
            if (card.Open)
                DrawSource();
        }
        SaveLayout(ref _config.LiveSourceCardOpen, sourceOpen);
        ImGui.Spacing();

        DrawOptionsAndDebug(preset);

        HandleLearn(preset);
        if (_computerKeyboard
            && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            && !ImGui.GetIO().WantTextInput)
        {
            // every character key, mapped or not: an unmapped key would still reach the game (its performance keybinds
            // play notes too). Esc, Enter, Tab, F-keys and the modifiers stay with the game.
            _keys.SetKeys(CharacterKeys.Concat(ComputerKeys.Select(k => k.Vk)).Append(_config.LiveOctaveDownKey).Append(_config.LiveOctaveUpKey));
            _keys.Capture();
        }
        FlushSave();
    }

    // ==================== Status ====================

    private void DrawStatus()
    {
        var state = _live.State;
        if (state.Session is not { } session)
        {
            ImUi.DrawColoredBanner("Live off: the MIDI input plays on this client only", Style.Colors.Gray);
            return;
        }

        var host = state.IsHost ? "this client" : session.HostName;
        var text = $"LIVE  ·  {session.Mode}  ·  preset \"{session.Preset.Name}\"  ·  Host: {host}";
        if (session.Mode == LiveMode.Ensemble)
            text += _timing.IsRunning ? "  ·  ensemble running" : "  ·  waiting for the ensemble to start";
        ImUi.DrawColoredBanner(text, session.Mode == LiveMode.Ensemble && !_timing.IsRunning ? Style.Colors.Orange : Style.Components.ButtonSuccessNormal);

        foreach (var problem in SessionProblems(session))
            ImGui.TextColored(Style.Colors.Orange, problem);
    }

    // What keeps this client (or the ensemble) from playing, as far as this client can see.
    private IEnumerable<string> SessionProblems(LiveSessionInfo session)
    {
        if (!_config.SyncClients)
            yield return "Client sync is off: the other clients do not receive the session.";

        var cid = DalamudApi.PlayerState.ContentId;
        var expected = LiveRouter.InstrumentFor(session.Preset, cid);
        if (expected == null)
            yield return "This character has no enabled slot with an instrument.";
        else if (!AgentPerformanceMode.IsInPerformanceMode || !InstrumentMatches(expected.Value))
            yield return $"This character does not hold its instrument ({InstrumentHelper.GetDisplayName(expected.Value)}): press Apply changes / equip all.";

        foreach (var slot in session.Preset.Slots)
        {
            if (slot.Enabled && slot.Cid != 0 && slot.Cid != cid && !_peers.Peers.Any(p => p.IsOnline && p.ContentId == slot.Cid))
                yield return $"Slot \"{slot.Name}\": {slot.CharacterName} is not running (pick the character again if it is another world's).";
        }

        if (session.Mode != LiveMode.Ensemble || _timing.IsRunning) yield break;

        var party = Plugin.Party.Current;
        if (!party.IsInParty)
        {
            yield return "Not in a party: an ensemble needs a party.";
            yield break;
        }

        var leader = party.LeaderContentId;
        var leaderRuns = leader == cid || _peers.Peers.Any(p => p.IsOnline && p.ContentId == leader);
        if (!leaderRuns)
            yield return $"The party leader ({party.Leader?.Name ?? "unknown"}) is not a local client: begin the ready check in the game.";
    }

    private static bool InstrumentMatches(uint expected)
    {
        var current = PerformanceState.CurrentInstrument;
        return current == expected || (InstrumentHelper.IsGuitar(current) && InstrumentHelper.IsGuitar(expected));
    }

    // ==================== Source ====================

    private void DrawSource()
    {
        var device = InputDeviceManager.CurrentInputDevice;
        ImGui.TextUnformatted("MIDI device:");
        ImGui.SameLine();
        if (device != null && _devices.IsListeningForEvents)
            ImGui.TextColored(Style.Colors.Green, device.DeviceName());
        else
            ImGui.TextColored(Style.Colors.Gray, _config.UseMidiInputDevice ? "none connected (choose one in the main window or the settings)" : "MIDI input is off in the settings");

        ImGui.TextUnformatted("MIDI file:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 320);
        ImGui.InputText("##LiveFilePath", ref _filePath, 1024, ImGuiInputTextFlags.ReadOnly);
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##LiveFileOpen", "Choose a .mid file"))
            OpenFileDialog();
        ImGui.SameLine();
        var fileSource = _live.FileSource;
        if (fileSource.IsPlaying)
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Stop, ImUiTone.Danger, "##LiveFileStop", "Stop the file"))
                fileSource.Stop();
        }
        else
        {
            using (ImRaii.Disabled(!File.Exists(_filePath)))
            {
                if (ImUi.IconButtonStyled(FontAwesomeIcon.Play, ImUiTone.Success, "##LiveFilePlay", "Play the file as if a DAW sent it (debug)"))
                {
                    if (!fileSource.Start(_filePath))
                        DalamudApi.ShowNotification("Could not read the MIDI file.", Dalamud.Interface.ImGuiNotification.NotificationType.Error);
                }
            }
        }
        ImUi.HelpMarker("""
        Debug source: plays the file as if the device sent it.
        Channels and timing are kept.
        """);

        ImGui.TextUnformatted("Virtual keyboard channel:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 90);
        var channel = _virtualChannel + 1;
        if (ImGui.InputInt("##LiveVirtualChannel", ref channel, 1, 1))
            _virtualChannel = Math.Clamp(channel, 1, 16) - 1;
        ImGui.SameLine();
        ImGui.Checkbox("Computer keyboard##LiveComputerKeyboard", ref _computerKeyboard);
        ImUi.HelpMarker("""
        While this window is focused, the keys set with the keyboard button play notes.
        The game does not receive these keys meanwhile (no performance keybinds, no movement).
        """);
        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Keyboard, "##LiveComputerKeysBtn", "Choose the keys of the computer keyboard"))
            ImGui.OpenPopup(ComputerKeysPopupId);
        if (_computerKeyboard)
        {
            ImGui.SameLine();
            ImGui.TextColored(Style.Colors.Gray, $"octave {_computerOctave}");
        }

        DrawComputerKeysPopup();
    }

    // ==================== Computer keyboard keys ====================

    private void DrawComputerKeysPopup()
    {
        using var popup = ImUi.Popup(ComputerKeysPopupId, ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup) return;

        ImGui.TextDisabled("Click a key to choose what it plays. Blue: a note (above the C of the current octave); green: octave down / up.");
        ImGui.Spacing();

        var keys = ComputerKeys;
        var clicked = ImUi.Keyboard("LiveComputerKeys", key =>
        {
            var held = _computerHeld.ContainsKey(key.Vk);
            if (key.Vk == _config.LiveOctaveDownKey)
                return new KeyboardKeyLook($"{key.Label}\nOct -", ImUiTone.Success, Tooltip: $"{key.Label}: octave down", Highlight: held);
            if (key.Vk == _config.LiveOctaveUpKey)
                return new KeyboardKeyLook($"{key.Label}\nOct +", ImUiTone.Success, Tooltip: $"{key.Label}: octave up", Highlight: held);
            var mapped = keys.FirstOrDefault(k => k.Vk == key.Vk);
            if (mapped != null)
            {
                var name = LiveComputerKeyboard.SemitoneName(mapped.Semitone);
                return new KeyboardKeyLook($"{key.Label}\n{name}", ImUiTone.Primary, Tooltip: $"{key.Label}: plays {name}", Highlight: held);
            }
            return new KeyboardKeyLook($"{key.Label}\n ", Muted: true, Tooltip: $"{key.Label}: not used");
        }, navigation: false, keyUnit: 38f, keyHeight: 38f);

        if (clicked != 0)
        {
            _assignKeyVk = clicked;
            ImGui.OpenPopup(AssignKeyPopupId);
        }
        DrawAssignKeyPopup();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        using (ImRaii.Disabled(_config.LiveComputerKeys == null
                   && _config.LiveOctaveDownKey == LiveComputerKeyboard.DefaultOctaveDownKey
                   && _config.LiveOctaveUpKey == LiveComputerKeyboard.DefaultOctaveUpKey))
        {
            if (ImGui.Button("Reset to default##LiveComputerKeysReset"))
            {
                ReleaseComputerKeys();
                _config.LiveComputerKeys = null;
                _config.LiveOctaveDownKey = LiveComputerKeyboard.DefaultOctaveDownKey;
                _config.LiveOctaveUpKey = LiveComputerKeyboard.DefaultOctaveUpKey;
                _live.SavePresets(); // saves and sends them to the other clients
            }
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(_config.LiveComputerKeys is { Count: 0 } && _config.LiveOctaveDownKey == 0 && _config.LiveOctaveUpKey == 0))
        {
            if (ImUi.GuardButton("Clear all##LiveComputerKeysClear", "Unassign every key (notes and octave keys), to map them from scratch.", ImUiTone.Danger))
            {
                ReleaseComputerKeys();
                _config.LiveComputerKeys = [];
                _config.LiveOctaveDownKey = 0;
                _config.LiveOctaveUpKey = 0;
                _live.SavePresets(); // saves and sends them to the other clients
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Close##LiveComputerKeysClose"))
            ImGui.CloseCurrentPopup();
    }

    private void DrawAssignKeyPopup()
    {
        using var popup = ImUi.Popup(AssignKeyPopupId);
        if (!popup) return;

        var vk = _assignKeyVk;
        ImGui.TextDisabled(KeyboardLayouts.LabelOf(vk));
        ImGui.Separator();

        var current = ComputerKeys.FirstOrDefault(k => k.Vk == vk);
        if (ImGui.Selectable("Not used", current == null && vk != _config.LiveOctaveDownKey && vk != _config.LiveOctaveUpKey))
            AssignComputerKey(vk, semitone: null, octave: 0);
        if (ImGui.Selectable($"Octave down{OctaveKeyNote(_config.LiveOctaveDownKey, vk)}", vk == _config.LiveOctaveDownKey))
            AssignComputerKey(vk, semitone: null, octave: -1);
        if (ImGui.Selectable($"Octave up{OctaveKeyNote(_config.LiveOctaveUpKey, vk)}", vk == _config.LiveOctaveUpKey))
            AssignComputerKey(vk, semitone: null, octave: 1);
        ImGui.Separator();

        // One row per octave above the current one, the 12 notes across: the same C three times reads as three octaves.
        // Each cell shows the note and, below it, the key that plays it: blue on this key, red on another key (taken:
        // one key per note, set that key to "Not used" first), plain when free.
        ImGui.TextDisabled("Note (from the C of the current octave)");
        var keys = ComputerKeys;
        var spacing = ImGui.GetStyle().ItemSpacing.X * 0.5f;
        var cell = ImGuiHelpers.ScaledVector2(34, 0) with { Y = ImGui.GetTextLineHeight() * 2f + ImGui.GetStyle().FramePadding.Y * 2f };
        var labelWidth = ImGui.CalcTextSize("Octave").X + ImGui.GetStyle().ItemSpacing.X * 2f;
        // the C at the top of the range (+3) goes at the end of the last row instead of a row of its own
        var octaves = (LiveComputerKeyboard.MaxSemitone - 1) / 12;
        for (var octave = 0; octave <= octaves; octave++)
        {
            var rowY = ImGui.GetCursorPosY();
            ImGui.SetCursorPosY(rowY + (cell.Y - ImGui.GetTextLineHeight()) * 0.5f);
            ImGui.TextUnformatted(octave == 0 ? "Octave" : $"+{octave}");
            var notesInRow = octave == octaves ? LiveComputerKeyboard.MaxSemitone - octave * 12 + 1 : 12;
            for (var note = 0; note < notesInRow; note++)
            {
                var semitone = octave * 12 + note;
                ImGui.SameLine(labelWidth + note * (cell.X + spacing));
                ImGui.SetCursorPosY(rowY);
                var usedBy = keys.FirstOrDefault(k => k.Vk != vk && k.Semitone == semitone);
                var mine = current?.Semitone == semitone;
                if (DrawNoteCell(semitone, usedBy, mine, cell) && usedBy == null)
                    AssignComputerKey(vk, semitone, octave: 0);
            }
            ImGui.SetCursorPosY(rowY + cell.Y + ImGui.GetStyle().ItemSpacing.Y * 0.5f);
        }

        ImGui.Spacing();
        DrawLegendSwatch(Style.Components.ButtonBlueNormal, "This key");
        ImGui.SameLine(0f, ImGui.GetStyle().ItemSpacing.X * 3f);
        DrawLegendSwatch(TakenNoteColor, "On another key (can't pick)");
        ImGui.SameLine(0f, ImGui.GetStyle().ItemSpacing.X * 3f);
        DrawLegendSwatch(ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg], "Free");
    }

    /// <summary>" (moves from Z)" when the octave role is on another key: picking it here takes it from that key.</summary>
    private static string OctaveKeyNote(int octaveKey, int vk) =>
        octaveKey != 0 && octaveKey != vk ? $"  (moves from {KeyboardLayouts.LabelOf(octaveKey)})" : string.Empty;

    private static readonly Vector4 TakenNoteColor = new(0.45f, 0.16f, 0.16f, 1f);

    /// <summary>A note cell of the key picker: the note's name on top, the key that plays it below. True when clicked.</summary>
    private static bool DrawNoteCell(int semitone, LiveComputerKey? usedBy, bool mine, Vector2 size)
    {
        var name = LiveComputerKeyboard.NoteName(semitone);
        // the color says only whether the note is taken: this key, another key, or free
        var color = mine ? Style.Components.ButtonBlueNormal
            : usedBy != null ? TakenNoteColor
            : ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg];
        var hovered = usedBy != null ? color : color with { X = color.X * 1.25f, Y = color.Y * 1.25f, Z = color.Z * 1.25f };

        bool clicked;
        using (ImRaii.PushId(semitone))
        using (ImRaii.PushColor(ImGuiCol.Button, color).Push(ImGuiCol.ButtonHovered, hovered).Push(ImGuiCol.ButtonActive, hovered))
            clicked = ImGui.Button(string.Empty, size);

        var min = ImGui.GetItemRectMin();
        var drawList = ImGui.GetWindowDrawList();
        var lineHeight = ImGui.GetTextLineHeight();
        var top = min.Y + (size.Y - lineHeight * 2f) * 0.5f;
        var nameColor = usedBy != null ? Style.Colors.Gray : Style.Colors.White;
        drawList.AddText(new Vector2(min.X + (size.X - ImGui.CalcTextSize(name).X) * 0.5f, top), ImGui.GetColorU32(nameColor), name);
        var keyLabel = usedBy != null ? KeyboardLayouts.LabelOf(usedBy.Vk) : string.Empty;
        if (keyLabel.Length > 0)
            drawList.AddText(new Vector2(min.X + (size.X - ImGui.CalcTextSize(keyLabel).X) * 0.5f, top + lineHeight),
                ImGui.GetColorU32(Style.Colors.Orange), keyLabel);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(usedBy != null
                ? $"{LiveComputerKeyboard.SemitoneName(semitone)}: already on {KeyboardLayouts.LabelOf(usedBy.Vk)}. Set that key to \"Not used\" first."
                : mine ? $"{LiveComputerKeyboard.SemitoneName(semitone)}: this key" : LiveComputerKeyboard.SemitoneName(semitone));
        return clicked;
    }

    private static void DrawLegendSwatch(Vector4 color, string label)
    {
        var size = ImGui.GetTextLineHeight();
        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(pos, pos + new Vector2(size, size), ImGui.GetColorU32(color), 3f * ImGuiHelpers.GlobalScale);
        ImGui.Dummy(new Vector2(size, size));
        ImGui.SameLine();
        ImGui.TextDisabled(label);
    }

    /// <summary>
    /// Gives <paramref name="vk"/> one role: a note (<paramref name="semitone"/>), octave down (-1) or up (+1), or
    /// none. The keys are saved on this client only.
    /// </summary>
    private void AssignComputerKey(int vk, int? semitone, int octave)
    {
        ReleaseComputerKeys();

        var keys = (_config.LiveComputerKeys ?? LiveComputerKeyboard.DefaultKeys)
            .Where(k => k.Vk != vk)
            .Select(k => new LiveComputerKey { Vk = k.Vk, Semitone = k.Semitone })
            .ToList();
        if (semitone is { } s)
            keys.Add(new LiveComputerKey { Vk = vk, Semitone = s });
        _config.LiveComputerKeys = keys;

        if (_config.LiveOctaveDownKey == vk) _config.LiveOctaveDownKey = 0;
        if (_config.LiveOctaveUpKey == vk) _config.LiveOctaveUpKey = 0;
        if (octave < 0) _config.LiveOctaveDownKey = vk;
        if (octave > 0) _config.LiveOctaveUpKey = vk;

        _live.SavePresets(); // saves and sends them to the other clients
        ImGui.CloseCurrentPopup();
    }

    private void OpenFileDialog()
    {
        _fileDialog.FileDialogManager.OpenFileDialog(
            title: "Live input: MIDI file",
            filters: "MIDI{.mid,.midi}",
            selectionCountMax: 1,
            callback: (result, paths) =>
            {
                if (result && paths.Count > 0 && File.Exists(paths[0]))
                    _filePath = paths[0];
            });
    }

    // ==================== Presets ====================

    private LiveRoutingPreset EnsurePreset()
    {
        if (_config.LiveRoutingPresets.Count == 0)
        {
            _config.LiveRoutingPresets.Add(NewPreset("Default"));
            _config.LiveSelectedPreset = "Default";
            Save();
        }
        return _live.SelectedPreset()!;
    }

    private LiveRoutingPreset NewPreset(string name)
    {
        var preset = new LiveRoutingPreset { Name = name };
        var cid = DalamudApi.PlayerState.ContentId;
        if (cid != 0)
            preset.Slots.Add(new LiveSlot { Name = "All", Cid = cid, CharacterName = DalamudApi.PlayerState.CharacterName ?? string.Empty });
        return preset;
    }

    private void DrawPresetBar(ref LiveRoutingPreset preset)
    {
        ImGui.TextUnformatted("Preset:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 200);
        if (_renaming)
        {
            if (ImGui.InputText("##LivePresetRename", ref _renameBuffer, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll))
                FinishRename(preset);
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Check, "##LivePresetRenameOk", "Rename"))
                FinishRename(preset);
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Times, "##LivePresetRenameCancel", "Cancel"))
                _renaming = false;
        }
        else
        {
            using (var combo = ImRaii.Combo("##LivePresetCombo", preset.Name))
            {
                if (combo)
                {
                    foreach (var p in _config.LiveRoutingPresets)
                    {
                        if (ImGui.Selectable($"{p.Name}##preset{p.GetHashCode()}", ReferenceEquals(p, preset)))
                        {
                            _config.LiveSelectedPreset = p.Name;
                            preset = p;
                            Save();
                        }
                    }
                }
            }

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Plus, "##LivePresetAdd", "New preset"))
            {
                var created = NewPreset(UniquePresetName("Preset"));
                _config.LiveRoutingPresets.Add(created);
                _config.LiveSelectedPreset = created.Name;
                preset = created;
                Save();
            }
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Copy, "##LivePresetCopy", "Duplicate"))
            {
                var copy = preset.Clone();
                copy.Name = UniquePresetName(preset.Name);
                _config.LiveRoutingPresets.Add(copy);
                _config.LiveSelectedPreset = copy.Name;
                preset = copy;
                Save();
            }
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Pen, "##LivePresetRename", "Rename"))
            {
                _renameBuffer = preset.Name;
                _renaming = true;
            }
            ImGui.SameLine();
            using (ImRaii.Disabled(_config.LiveRoutingPresets.Count <= 1))
            {
                if (ImUi.IconButtonStyled(FontAwesomeIcon.Trash, ImUiTone.Danger, "##LivePresetDelete", "Delete (Ctrl+click)") && ImGui.GetIO().KeyCtrl)
                {
                    _config.LiveRoutingPresets.Remove(preset);
                    preset = _config.LiveRoutingPresets[0];
                    _config.LiveSelectedPreset = preset.Name;
                    Save();
                }
            }
        }

        ImGui.SameLine(0, ImGuiHelpers.GlobalScale * 24);
        ImGui.TextUnformatted("Mode:");
        ImGui.SameLine();
        var mode = (int)preset.DefaultMode;
        if (ImGui.RadioButton("Solo##LiveModeSolo", ref mode, (int)LiveMode.Solo))
        {
            preset.DefaultMode = LiveMode.Solo;
            Save();
        }
        ImGui.SameLine();
        if (ImGui.RadioButton("Ensemble##LiveModeEnsemble", ref mode, (int)LiveMode.Ensemble))
        {
            preset.DefaultMode = LiveMode.Ensemble;
            Save();
        }
        ImUi.HelpMarker("""
        Solo: each client plays at once, any notes and pauses.

        Ensemble: the party leader begins a ready check.
        The notes play from the ensemble start.
        The game ends it after ~3 s of silence from everyone.
        """);
    }

    private void FinishRename(LiveRoutingPreset preset)
    {
        var name = _renameBuffer.Trim();
        if (name.Length > 0 && _config.LiveRoutingPresets.All(p => ReferenceEquals(p, preset) || p.Name != name))
        {
            preset.Name = name;
            _config.LiveSelectedPreset = name;
            Save();
        }
        _renaming = false;
    }

    private string UniquePresetName(string baseName)
    {
        for (var i = 2; ; i++)
        {
            var name = $"{baseName} {i}";
            if (_config.LiveRoutingPresets.All(p => p.Name != name)) return name;
        }
    }

    // ==================== Slots ====================

    private void DrawSlotsTable(LiveRoutingPreset preset)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.SizingFixedFit;
        if (!ImGui.BeginTable("##LiveSlots", 10, flags))
            return;

        var scale = ImGuiHelpers.GlobalScale;
        ImGui.TableSetupColumn("##on", ImGuiTableColumnFlags.WidthFixed, 22 * scale);
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthFixed, 150 * scale);
        ImGui.TableSetupColumn("Instr.", ImGuiTableColumnFlags.WidthFixed, 40 * scale);
        ImGui.TableSetupColumn("Channels", ImGuiTableColumnFlags.WidthFixed, 80 * scale);
        ImGui.TableSetupColumn("Range", ImGuiTableColumnFlags.WidthFixed, 170 * scale);
        ImGui.TableSetupColumn("Transp.", ImGuiTableColumnFlags.WidthFixed, 90 * scale);
        ImGui.TableSetupColumn("Chords", ImGuiTableColumnFlags.WidthFixed, 90 * scale);
        ImGui.TableSetupColumn("##light", ImGuiTableColumnFlags.WidthFixed, 16 * scale);
        ImGui.TableSetupColumn("##del", ImGuiTableColumnFlags.WidthFixed, 26 * scale);
        ImGui.TableHeadersRow();

        var changed = false;
        var remove = -1;
        var now = LiveRouter.NowMs;

        for (var i = 0; i < preset.Slots.Count; i++)
        {
            var slot = preset.Slots[i];
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            changed |= ImGui.Checkbox("##enabled", ref slot.Enabled);

            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            changed |= ImGui.InputText("##name", ref slot.Name, 64);

            ImGui.TableNextColumn();
            changed |= DrawCharacterCombo(preset, slot);

            ImGui.TableNextColumn();
            var instrument = slot.Instrument;
            if (InstrumentPicker.Draw($"LiveSlot{i}", ref instrument, ImGuiHelpers.ScaledVector2(26, 26)))
            {
                slot.Instrument = instrument;
                changed = true;
            }

            ImGui.TableNextColumn();
            changed |= DrawChannels(slot);

            ImGui.TableNextColumn();
            changed |= DrawRange(slot, i);

            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            changed |= ImGui.InputInt("##transpose", ref slot.Transpose, 1, 12);
            ImUi.ToolTip("Semitones (+/- buttons; Ctrl = octave)");

            ImGui.TableNextColumn();
            changed |= DrawChordMode(slot);

            ImGui.TableNextColumn();
            var color = SlotColors[i % SlotColors.Length];
            var lit = now - _live.Keyboard.LastSlotActivity(i) < 150;
            DrawLight(lit ? color : color with { W = 0.25f });

            ImGui.TableNextColumn();
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Trash, ImUiTone.Danger, "##del", "Remove the slot"))
                remove = i;
        }

        ImGui.EndTable();

        if (remove >= 0)
        {
            preset.Slots.RemoveAt(remove);
            changed = true;
        }

        if (ImUi.IconButton(FontAwesomeIcon.Plus, "##LiveSlotAdd", "Add a slot"))
        {
            // the first character without a slot (nobody when every one has one)
            var (cid, name) = Characters().FirstOrDefault(c => preset.Slots.All(s => s.Cid != c.Cid));
            preset.Slots.Add(new LiveSlot
            {
                Name = $"Part {preset.Slots.Count + 1}",
                Cid = cid,
                CharacterName = name ?? string.Empty,
                ChannelMask = FirstFreeChannelMask(preset),
            });
            changed = true;
        }

        if (changed)
            Save();
    }

    /// <summary>A new slot starts on the first channel no other slot picked (all channels when every one is taken).</summary>
    private static ushort FirstFreeChannelMask(LiveRoutingPreset preset)
    {
        var used = 0;
        foreach (var slot in preset.Slots)
            if (slot.ChannelMask != LiveRouter.AllChannels)
                used |= slot.ChannelMask;
        for (var ch = 0; ch < 16; ch++)
            if ((used & (1 << ch)) == 0)
                return (ushort)(1 << ch);
        return LiveRouter.AllChannels;
    }

    private static readonly (LiveChordMode Mode, string Label, string Help)[] ChordModes =
    [
        (LiveChordMode.Off, "Off", "Every note is played as it arrives; each one cuts the one before."),
        (LiveChordMode.Arpeggio, "Arpeggio", "Plays a chord once, low to high, and holds the highest note, like MIDI playback."),
        (LiveChordMode.Split, "Split", "The parts on Split with the same channels and range share a chord, one note each:\nthe first part in the table gets the highest note. Notes past the number of parts are dropped."),
    ];

    private static bool DrawChordMode(LiveSlot slot)
    {
        var changed = false;
        var current = ChordModes.FirstOrDefault(m => m.Mode == slot.Chords, ChordModes[0]);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##chords", current.Label);
        if (!combo)
        {
            ImUi.ToolTip($"{current.Label}: {current.Help}");
            return false;
        }

        foreach (var (mode, label, help) in ChordModes)
        {
            if (ImGui.Selectable(label, mode == slot.Chords))
            {
                slot.Chords = mode;
                changed = true;
            }
            ImUi.ToolTip(help);
        }
        return changed;
    }

    private static void DrawLight(Vector4 color)
    {
        var pos = ImGui.GetCursorScreenPos();
        var radius = 5f * ImGuiHelpers.GlobalScale;
        var center = pos + new Vector2(radius + 1, ImGui.GetFrameHeight() / 2);
        ImGui.GetWindowDrawList().AddCircleFilled(center, radius, ImGui.GetColorU32(color));
        ImGui.Dummy(new Vector2(radius * 2 + 2, ImGui.GetFrameHeight()));
    }

    /// <summary>One slot per character: the list leaves out the characters other slots of the preset already have.</summary>
    private bool DrawCharacterCombo(LiveRoutingPreset preset, LiveSlot slot)
    {
        var changed = false;
        var label = string.IsNullOrEmpty(slot.CharacterName) ? (slot.Cid == 0 ? "(nobody)" : slot.Cid.ToString()) : slot.CharacterName;
        var online = _peers.Peers.Any(p => p.IsOnline && p.ContentId == slot.Cid) || slot.Cid == DalamudApi.PlayerState.ContentId;
        ImGui.SetNextItemWidth(-1);
        using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Gray, !online))
        using (var combo = ImRaii.Combo("##character", label))
        {
            if (!combo)
            {
                if (!online) ImUi.ToolTip($"{label} is not running here (or client sync is off). A character with the same name on another world is another character: pick it again.");
                return false;
            }

            var any = false;
            foreach (var (cid, name) in Characters())
            {
                if (cid != slot.Cid && preset.Slots.Any(s => s != slot && s.Cid == cid)) continue;
                any = true;
                if (ImGui.Selectable($"{name}##{cid}", cid == slot.Cid))
                {
                    slot.Cid = cid;
                    slot.CharacterName = name;
                    changed = true;
                }
            }
            if (!any)
                ImGui.TextDisabled("Every character already has a slot");
        }
        return changed;
    }

    // this client, the local clients (peers), and the party; "Name@World", since characters on other worlds share names
    private List<(ulong Cid, string Name)> Characters()
    {
        var result = new List<(ulong, string)>();
        void Add(ulong cid, string name, uint worldId)
        {
            if (cid != 0 && result.All(r => r.Item1 != cid))
                result.Add((cid, WithWorld(name, worldId)));
        }

        Add(DalamudApi.PlayerState.ContentId, DalamudApi.PlayerState.CharacterName ?? "This character", DalamudApi.PlayerState.HomeWorld.RowId);
        foreach (var peer in _peers.Peers.Where(p => p.IsOnline))
            Add(peer.ContentId, peer.Name, peer.Presence.HomeWorldId);
        foreach (var member in Plugin.Party.Current.Members)
            Add(member.ContentId, member.Name, member.HomeWorldId);
        return result;
    }

    private static string WithWorld(string name, uint worldId)
    {
        var world = worldId == 0 ? null : DalamudApi.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(worldId)?.Name.ToString();
        return string.IsNullOrEmpty(world) ? name : $"{name}@{world}";
    }

    private bool DrawChannels(LiveSlot slot)
    {
        var changed = false;
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##channels", LiveRouter.ChannelsLabel(slot.ChannelMask), ImGuiComboFlags.HeightLargest);
        ImUi.ToolTip("MIDI channels this slot plays");
        if (!combo) return false;

        if (ImGui.Selectable("All##channelsAll", false, ImGuiSelectableFlags.DontClosePopups))
        {
            slot.ChannelMask = LiveRouter.AllChannels;
            changed = true;
        }
        if (ImGui.Selectable("None##channelsNone", false, ImGuiSelectableFlags.DontClosePopups))
        {
            slot.ChannelMask = 0;
            changed = true;
        }
        ImGui.Separator();

        for (var ch = 0; ch < 16; ch++)
        {
            var on = LiveRouter.AcceptsChannel(slot.ChannelMask, ch);
            if (ImGui.Checkbox($"Channel {ch + 1}##ch{ch}", ref on))
            {
                slot.ChannelMask ^= (ushort)(1 << ch);
                changed = true;
            }
        }
        return changed;
    }

    private bool DrawRange(LiveSlot slot, int index)
    {
        var changed = false;
        var width = 58 * ImGuiHelpers.GlobalScale;

        ImGui.SetNextItemWidth(width);
        changed |= ImGui.DragInt("##min", ref slot.NoteMin, 0.2f, LiveRouter.MinNote, LiveRouter.MaxNote, LiveRouter.NoteName(slot.NoteMin));
        ImUi.ToolTip("Lowest note (drag, or Ctrl+click to type the MIDI number)");
        ImGui.SameLine(0, 2);
        if (LearnButton(index, isMin: true)) changed = true;

        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.DragInt("##max", ref slot.NoteMax, 0.2f, LiveRouter.MinNote, LiveRouter.MaxNote, LiveRouter.NoteName(slot.NoteMax));
        ImUi.ToolTip("Highest note");
        ImGui.SameLine(0, 2);
        if (LearnButton(index, isMin: false)) changed = true;

        if (changed && slot.NoteMin > slot.NoteMax)
            (slot.NoteMin, slot.NoteMax) = (slot.NoteMax, slot.NoteMin);
        return changed;
    }

    private bool LearnButton(int index, bool isMin)
    {
        var learning = _learn is { } l && l.Slot == index && l.IsMin == isMin;
        var tone = learning ? ImUiTone.Warning : ImUiTone.Default;
        if (ImUi.IconButtonStyled(FontAwesomeIcon.Keyboard, tone, isMin ? "##learnMin" : "##learnMax", learning ? "Press a key on the source…" : "Learn: set from the next key pressed"))
            _learn = learning ? null : (index, isMin, _live.Keyboard.LastNoteOn?.Count ?? -1);
        return false;
    }

    private void HandleLearn(LiveRoutingPreset preset)
    {
        if (_learn is not { } learn || _live.Keyboard.LastNoteOn is not { } last || last.Count == learn.Count) return;
        if (learn.Slot < preset.Slots.Count)
        {
            var slot = preset.Slots[learn.Slot];
            if (learn.IsMin) slot.NoteMin = last.Note; else slot.NoteMax = last.Note;
            if (slot.NoteMin > slot.NoteMax) (slot.NoteMin, slot.NoteMax) = (slot.NoteMax, slot.NoteMin);
            Save();
        }
        _learn = null;
    }

    // ==================== Keyboard ====================

    private void DrawKeyboard(LiveRoutingPreset preset)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var whiteH = 64f * scale;
        var zoneH = ImGui.GetTextLineHeight();

        // the part bars can be hidden (Options): the held keys keep the color of their part
        var enabledSlots = _config.LiveShowPartBars
            ? preset.Slots.Select((s, i) => (s, i)).Where(x => x.s.Enabled).ToList()
            : [];
        var zonesH = enabledSlots.Count * (zoneH + 1);

        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var layout = new PianoKeyboard.HorizontalLayout(origin.X, ImGui.GetContentRegionAvail().X, KeyboardLow, KeyboardHigh, 6f * scale);

        // zones: one bar per enabled slot over the notes it plays (its range), in the slot's color, named
        var mouse = ImGui.GetMousePos();
        var windowHovered = ImGui.IsWindowHovered();
        for (var z = 0; z < enabledSlots.Count; z++)
        {
            var (slot, index) = enabledSlots[z];
            if (slot.NoteMax < KeyboardLow || slot.NoteMin > KeyboardHigh) continue;
            var y = origin.Y + z * (zoneH + 1);
            var color = SlotColors[index % SlotColors.Length];
            var min = new Vector2(layout.KeyLeft(slot.NoteMin), y);
            var max = new Vector2(layout.KeyRight(slot.NoteMax), y + zoneH);
            draw.AddRectFilled(min, max, ImGui.GetColorU32(color with { W = 0.55f }), 2f);
            draw.PushClipRect(min, max, true);
            draw.AddText(min + new Vector2(4 * scale, 0), ImGui.GetColorU32(ImGuiCol.Text),
                $"{slot.Name} - {slot.CharacterName} ({LiveRouter.ChannelsLabel(slot.ChannelMask)})");
            draw.PopClipRect();
            if (windowHovered && mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y)
                ImGui.SetTooltip($"{slot.Name}: {slot.CharacterName}\nChannels {LiveRouter.ChannelsLabel(slot.ChannelMask)}, notes {LiveRouter.NoteName(slot.NoteMin)}-{LiveRouter.NoteName(slot.NoteMax)}"
                    + (slot.Transpose != 0 ? $", transpose {slot.Transpose:+0;-0}" : string.Empty));
        }

        var keysY = origin.Y + zonesH + 2 * scale;
        // a held key takes the color of the part that plays it (same channel and range), gray when no part plays it
        var hovered = PianoKeyboard.DrawHorizontal(draw, layout, keysY, whiteH, PianoKeyColors.Neutral, n =>
        {
            var channel = n == _virtualHeldNote || _computerHeld.ContainsValue(n) ? _virtualChannel
                : _live.Keyboard.IsHeld(n) ? _live.Keyboard.HeldChannel(n) : -1;
            return channel < 0 ? null : ImGui.GetColorU32(ZoneColor(preset, n, channel) ?? UnroutedKeyColor);
        });
        if (_computerKeyboard && _config.LiveShowComputerKeyLabels)
            DrawComputerKeyLabels(draw, layout, keysY, whiteH);

        ImGui.SetCursorScreenPos(new Vector2(origin.X, keysY));
        ImGui.InvisibleButton("##LiveKeyboard", new Vector2(MathF.Max(1, layout.Width), whiteH));
        var active = ImGui.IsItemActive();
        if (ImGui.IsItemHovered() && hovered >= 0)
            ImUi.ToolTip(LiveRouter.NoteName(hovered));

        // click / drag plays the virtual keyboard on the selected channel
        var target = active && ImGui.IsMouseDown(ImGuiMouseButton.Left) ? hovered : -1;
        if (target != _virtualHeldNote)
        {
            ReleaseVirtualNotes();
            if (target >= 0)
            {
                _live.Submit(new NoteOnEvent((SevenBitNumber)target, (SevenBitNumber)100) { Channel = (FourBitNumber)_virtualChannel });
                _virtualHeldNote = target;
            }
        }
    }

    /// <summary>Space, digits, letters and punctuation: the keys kept from the game while the computer keyboard plays.</summary>
    private static readonly int[] CharacterKeys =
        [0x20, .. Enumerable.Range(0x30, 10), .. Enumerable.Range(0x41, 26), .. Enumerable.Range(0xBA, 7), .. Enumerable.Range(0xDB, 4), 0xC1, 0xC2, 0xE2]; // C1/C2: ABNT2 / and keypad ., E2: the extra key of ISO layouts

    private static readonly Vector4 UnroutedKeyColor = new(0.55f, 0.55f, 0.55f, 1f);

    /// <summary>
    /// The computer key on each piano key it plays now (at the current octave), at the bottom of the key, so the
    /// mapping and the octave read on the piano itself.
    /// </summary>
    private void DrawComputerKeyLabels(ImDrawListPtr draw, PianoKeyboard.HorizontalLayout layout, float top, float whiteHeight)
    {
        var baseNote = (_computerOctave + 1) * 12;
        var lineHeight = ImGui.GetTextLineHeight();
        foreach (var key in ComputerKeys)
        {
            var note = baseNote + key.Semitone;
            if (note < layout.Low || note > layout.High) continue;
            var label = KeyboardLayouts.LabelOf(key.Vk);
            var black = PianoKeyboard.IsBlack(note);
            var width = black ? layout.BlackWidth : layout.WhiteWidth;
            var bottom = top + (black ? whiteHeight * PianoKeyboard.BlackKeyLength : whiteHeight) - 2f;
            var textSize = ImGui.CalcTextSize(label);
            var pos = new Vector2(layout.KeyLeft(note) + (width - textSize.X) * 0.5f, bottom - lineHeight - (black ? 0f : lineHeight));
            draw.AddText(pos, ImGui.GetColorU32(black ? Style.Colors.White : Style.Colors.Black), label);
        }
    }

    private static Vector4? ZoneColor(LiveRoutingPreset preset, int note, int channel)
    {
        for (var i = 0; i < preset.Slots.Count; i++)
        {
            var slot = preset.Slots[i];
            if (slot.Enabled && LiveRouter.AcceptsChannel(slot.ChannelMask, channel) && LiveRouter.AcceptsNote(slot, note))
                return SlotColors[i % SlotColors.Length];
        }
        return null;
    }

    private void ReleaseVirtualNotes()
    {
        if (_virtualHeldNote >= 0)
        {
            _live.Submit(new NoteOffEvent((SevenBitNumber)_virtualHeldNote, SevenBitNumber.MinValue) { Channel = (FourBitNumber)_virtualChannel });
            _virtualHeldNote = -1;
        }

        ReleaseComputerKeys();
    }

    // The computer keyboard: GameKeyCapture reads the keys before the game handles its input (Dalamud only passes the
    // letter keys to ImGui while a text field is edited) and keeps them from the game (performance keybinds, movement)
    // while this window has the focus. Raised on the framework thread, like Draw.
    private void OnComputerKey(int vk, bool down)
    {
        if (vk == _config.LiveOctaveDownKey || vk == _config.LiveOctaveUpKey)
        {
            if (down)
                _computerOctave = vk == _config.LiveOctaveDownKey
                    ? Math.Max(-1, _computerOctave - 1)
                    : Math.Min(8, _computerOctave + 1);
            return;
        }

        if (!down)
        {
            if (_computerHeld.Remove(vk, out var held))
                ComputerNoteOff(held);
            return;
        }

        var computerKey = ComputerKeys.FirstOrDefault(k => k.Vk == vk);
        if (computerKey == null || _computerHeld.ContainsKey(vk))
            return;
        var note = (_computerOctave + 1) * 12 + computerKey.Semitone;
        _computerHeld[vk] = note;
        if (note is >= 0 and <= 127)
            _live.Submit(new NoteOnEvent((SevenBitNumber)note, (SevenBitNumber)100) { Channel = (FourBitNumber)_virtualChannel });
    }

    private void ReleaseComputerKeys()
    {
        foreach (var note in _computerHeld.Values)
            ComputerNoteOff(note);
        _computerHeld.Clear();
    }

    private void ComputerNoteOff(int note)
    {
        if (note is >= 0 and <= 127)
            _live.Submit(new NoteOffEvent((SevenBitNumber)note, SevenBitNumber.MinValue) { Channel = (FourBitNumber)_virtualChannel });
    }

    // ==================== Session ====================

    private void DrawSessionButtons(LiveRoutingPreset preset)
    {
        var state = _live.State;
        if (!state.IsActive)
        {
            var label = preset.DefaultMode == LiveMode.Ensemble ? "Start live (ensemble)" : "Start live (solo)";
            if (ImUi.ButtonStyled($"{label}##LiveStart", ImUiTone.Success))
            {
                FlushSave(now: true);
                _live.Start(preset, preset.DefaultMode);
            }
            ImUi.ToolTip(preset.DefaultMode == LiveMode.Ensemble
                ? "This client becomes the Host and every client equips its instrument. Then start the ensemble."
                : "This client becomes the Host: every client equips its instrument and plays its slots.");

            ImGui.SameLine();
            if (ImUi.ButtonStyled("Equip all##LiveEquipAll", ImUiTone.Primary))
            {
                FlushSave(now: true);
                _live.EquipAll(preset);
            }
            ImUi.ToolTip("Every client equips the instrument of its slot in this preset");

            ImGui.SameLine();
            DrawUnequipAllButton();
        }
        else
        {
            if (ImUi.ButtonStyled("Stop live##LiveStop", ImUiTone.Danger))
            {
                ReleaseVirtualNotes();
                _live.Stop();
            }

            if (state.IsHost)
            {
                ImGui.SameLine();
                if (ImUi.ButtonStyled("Apply changes / equip all##LiveApply", ImUiTone.Primary))
                {
                    FlushSave(now: true);
                    _live.UpdatePreset(preset);
                }
                ImUi.ToolTip("Sends this preset to every client and equips the instruments again");

                ImGui.SameLine();
                DrawUnequipAllButton();

                if (state.IsEnsemble)
                {
                    ImGui.SameLine();
                    if (!AgentPerformanceMetronome.IsEnsembleModeRunning)
                    {
                        if (ImUi.ButtonStyled("Start ensemble##LiveEnsembleStart", ImUiTone.Success))
                            _live.BeginEnsemble();
                        ImUi.ToolTip("""
                        Every client equips its instrument, then the party
                        leader begins the ready check.
                        The notes play after the countdown.
                        """);
                    }
                    else
                    {
                        if (ImUi.ButtonStyled("Stop ensemble##LiveEnsembleStop", ImUiTone.Warning))
                            _live.StopEnsemble();
                        ImUi.ToolTip("The party leader stops the ensemble (no automatic restart)");
                    }
                }
            }
        }

        ImGui.SameLine();
        if (ImUi.ButtonStyled("Panic##LivePanic", ImUiTone.Warning))
        {
            ReleaseVirtualNotes();
            _live.Panic();
        }
        ImUi.ToolTip("Every client releases its key");
    }

    private void DrawUnequipAllButton()
    {
        if (ImUi.ButtonStyled("Unequip all##LiveUnequipAll", ImUiTone.Default))
        {
            ReleaseVirtualNotes();
            _live.UnequipAll();
        }
        ImUi.ToolTip("Every client releases its key and puts its instrument away");
    }

    private void DrawOptionsAndDebug(LiveRoutingPreset preset)
    {
        var optionsOpen = _config.LiveOptionsCardOpen;
        using (var card = ImUi.CollapsibleCard("Options###LiveOptionsCard", ref optionsOpen, FontAwesomeIcon.Cog))
        {
            if (card.Open)
            {
                DrawOptions();
                ImGui.Spacing();
                DrawChordOptions(preset);
            }
        }
        SaveLayout(ref _config.LiveOptionsCardOpen, optionsOpen);
        ImGui.Spacing();

        // closed at each start: only for checking the timing between the clients
        using (var card = ImUi.CollapsibleCard("Debug###LiveDebugCard", FontAwesomeIcon.Bug, defaultOpen: false))
        {
            if (card.Open)
                DrawDebug();
        }
    }

    private void DrawOptions()
    {
        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 160);
        if (ImGui.SliderInt("Sync buffer (ms)##LiveBuffer", ref _config.LiveBufferMs, 0, 200))
            Save();
        ImUi.HelpMarker("""
        Live ensemble: how long after the Host every client
        plays a note. It hides the delay between the clients.
        Raise it when the debug section shows late events.

        Not used in solo: notes play on arrival.
        """);

        if (ImGui.Checkbox("Restart the ensemble when it ends##LiveRestart", ref _config.LiveAutoRestart))
            Save();
        ImUi.HelpMarker("""
        The game ends an ensemble after ~3 s of silence.
        The party leader then begins a new ready check and
        every client starts again after the countdown.

        Notes played before zero are not sent to the game.
        """);

        var showPartBars = _config.LiveShowPartBars;
        if (ImGui.Checkbox("Show the part bars over the keyboard##LivePartBars", ref showPartBars))
            SaveLayout(ref _config.LiveShowPartBars, showPartBars);
        ImUi.HelpMarker("""
        One bar per enabled part, over the notes it plays.
        When hidden, held keys keep the color of their part.
        """);

        var showKeyLabels = _config.LiveShowComputerKeyLabels;
        if (ImGui.Checkbox("Show the computer keys on the piano##LiveComputerKeyLabels", ref showKeyLabels))
            SaveLayout(ref _config.LiveShowComputerKeyLabels, showKeyLabels);
        ImUi.HelpMarker("""
        With the computer keyboard on, each piano key shows
        the computer key that plays it at the current octave.
        """);
    }

    private static readonly LiveChordSettings DefaultChords = new();

    // A slider with its help; right click, or the button shown when the value is not the default, resets it
    private static bool ChordSlider(string label, ref int value, int defaultValue, int min, int max, string help)
    {
        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 160);
        var changed = ImGui.SliderInt(label, ref value, min, max, "%d", ImGuiSliderFlags.AlwaysClamp);
        var reset = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        ImUi.ToolTip($"Right click: reset to {defaultValue}");
        ImUi.HelpMarker(help);

        if (value != defaultValue)
        {
            ImGui.SameLine();
            reset |= ImUi.IconButton(FontAwesomeIcon.Undo, $"##Reset{label}", $"Reset to {defaultValue}");
        }

        if (!reset || value == defaultValue) return changed;
        value = defaultValue;
        return true;
    }

    // Kept in the preset; a running session on this client takes them at once
    private void DrawChordOptions(LiveRoutingPreset preset)
    {
        var chords = preset.Chords;
        var defaults = DefaultChords;
        var changed = false;

        ImGui.TextDisabled("Chords (parts on Arpeggio or Split, this preset)");

        changed |= ChordSlider("Chord detection (ms)##LiveChordGap", ref chords.GapMs, defaults.GapMs, 5, 100, """
            Keys pressed at most this far apart are one chord.
            Every note waits this long, so more adds delay.

            Raise it if chords are read as single notes.
            Lower it if fast melodies are read as chords.
            The debug section shows how the last keys were read.
            """);

        changed |= ChordSlider("Longest chord (ms)##LiveChordMax", ref chords.MaxMs, defaults.MaxMs, 5, 200, """
            A chord takes no more keys this long after its first,
            so a fast run does not become one long chord.

            Never less than the chord detection time.
            """);

        changed |= ChordSlider("Arpeggio notes##LiveChordArpeggio", ref chords.ArpeggioMaxNotes, defaults.ArpeggioMaxNotes, 1, 8, """
            The most notes played of one chord.
            The highest and lowest are kept; the others are
            dropped from the middle.

            More notes take longer to reach the highest one.
            """);

        changed |= ChordSlider("Split legato (semitones)##LiveChordLegato", ref chords.LegatoSemitones, defaults.LegatoSemitones, 0, 24, """
            A single note this close to a held one stays on the
            same part, so a melody does not jump between parts.

            A note farther away (melody over a held bass) goes
            to a free part.
            """);

        if (!changed) return;
        _live.UpdateChordSettings(chords);
        Save();
    }

    private void DrawDebug()
    {
        var stats = _live.Stats;
        ImGui.TextUnformatted($"Received {stats.Received}   Played {stats.Played}   Not for this client {stats.Filtered}   Before ensemble start {stats.Gated}   Late {stats.Late}");
        if (stats.Latency() is { } latency)
            ImGui.TextUnformatted($"Host → this client: p50 {latency.P50:0.0} ms   p99 {latency.P99:0.0} ms   max {latency.Max:0.0} ms");
        else
            ImGui.TextColored(Style.Colors.Gray, "Host → this client: no event from another client yet (open this window on a receiving client)");
        if (ImGui.Button("Reset##LiveStatsReset"))
            stats.Reset();

        ImGui.Spacing();
        ImGui.TextDisabled("Last keys (Host, parts on Arpeggio or Split)");
        foreach (var decision in _live.ChordDecisions().Reverse())
        {
            var since = decision.SincePreviousMs is { } ms ? $"{ms:0} ms after the previous key" : "first key";
            ImGui.TextUnformatted(decision.Pressed > 1
                ? $"Chord: {decision.Pressed} keys in {decision.SpreadMs:0} ms, {decision.Played} played, {since}"
                : $"Single note: {since}");
        }
    }

    // Saves and sends the presets to the other clients, once the edits pause (a name typed key by key is one send).
    private void Save() => _saveDueMs = LiveRouter.NowMs + 300;

    // A layout choice of this window: saved on this client only, nothing is sent
    private void SaveLayout(ref bool setting, bool value)
    {
        if (setting == value) return;
        setting = value;
        _config.SaveInBackground();
    }

    private void FlushSave(bool now = false)
    {
        if (_saveDueMs == 0 || (!now && LiveRouter.NowMs < _saveDueMs)) return;
        _saveDueMs = 0;
        _live.SavePresets();
    }
}
