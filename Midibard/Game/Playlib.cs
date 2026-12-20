using System;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace MidiBard;

// Drives the game's performance UI by firing addon callbacks
public static unsafe class Playlib
{
    // Callback values understood by PerformanceMode / PerformanceModeWide.
    private const int KeyPress = 1;
    private const int KeyRelease = 2;

    private static AtkUnitBase* GetAddon(ReadOnlySpan<byte> name)
        => RaptureAtkModule.Instance()->RaptureAtkUnitManager.GetAddonByName(name);

    private static AtkUnitBase* GetAddon(string name)
        => RaptureAtkModule.Instance()->RaptureAtkUnitManager.GetAddonByName(name);

    private static AtkValue Int(int value) => new() { Type = AtkValueType.Int, Int = value };
    private static AtkValue Int64(long value) => new() { Type = AtkValueType.Int64, Int64 = value };
    private static AtkValue Bool(bool value) => new() { Type = AtkValueType.Bool, Bool = value };

    public static void FireCallback(AtkUnitBase* addon, ReadOnlySpan<AtkValue> values)
    {
        if (addon == null) throw new ArgumentException("addon pointer is null", nameof(addon));

        fixed (AtkValue* valuesPtr = values)
        {
            addon->FireCallback((uint)values.Length, valuesPtr, true);
        }
    }

    public static bool FireCallback(string addonName, ReadOnlySpan<AtkValue> values)
    {
        var addon = GetAddon(addonName);
        if (addon == null) return false;
        FireCallback(addon, values);
        return true;
    }

    public static bool PressKey(int keynumber, ref int offset, ref int octave)
    {
        if (!TryGetPerformanceWindow(out var miniMode, out var addon))
            return false;

        int newOffset = 0, newOctave = 0;

        if (miniMode)
            keynumber = ConvertMiniKeyNumber(keynumber, ref newOffset, ref newOctave);

        offset = newOffset;
        octave = newOctave;
        FireCallback(addon, [Int(KeyPress), Int64(keynumber)]);
        return true;
    }

    public static bool ReleaseKey(int keynumber)
    {
        if (!TryGetPerformanceWindow(out var miniMode, out var addon))
            return false;

        if (miniMode) keynumber = ConvertMiniKeyNumber(keynumber);

        FireCallback(addon, [Int(KeyRelease), Int64(keynumber)]);
        return true;
    }

    private static int ConvertMiniKeyNumber(int keynumber)
    {
        int offset = 0, octave = 0;
        return ConvertMiniKeyNumber(keynumber, ref offset, ref octave);
    }

    private static int ConvertMiniKeyNumber(int keynumber, ref int offset, ref int octave)
    {
        keynumber -= 12;
        switch (keynumber)
        {
            case < 0:
                keynumber += 12;
                offset = -12;
                octave = -1;
                break;
            case > 12:
                keynumber -= 12;
                offset = 12;
                octave = 1;
                break;
        }

        return keynumber;
    }

    // Prefers the full keyboard (Wide); falls back to the one-octave mini keyboard.
    private static bool TryGetPerformanceWindow(out bool miniMode, out AtkUnitBase* addon)
    {
        addon = GetAddon("PerformanceModeWide"u8);
        if (addon != null && addon->IsVisible)
        {
            miniMode = false;
            return true;
        }

        addon = GetAddon("PerformanceMode"u8);
        if (addon != null && addon->IsVisible)
        {
            miniMode = true;
            return true;
        }

        miniMode = false;
        return false;
    }

    public const float DefaultKeyboardScale = 1f;
    public const float MinKeyboardScale = 0.05f;
    public const float MaxKeyboardScale = 3f;

    private static ReadOnlySpan<byte> WideKeyboardName => "PerformanceModeWide"u8;
    private static ReadOnlySpan<byte> MiniKeyboardName => "PerformanceMode"u8;

    // Reads the scale of the performance keyboard: the open window (Wide or mini) when there is one, otherwise the
    // value the game saved for it (AddonConfig), so it can be read without being in performance mode.
    // False when the keyboard is closed and the game has no saved value (never opened on this character).
    public static bool TryGetKeyboardScale(out float scale)
    {
        if (TryGetPerformanceWindow(out _, out var addon))
        {
            scale = addon->Scale;
            return true;
        }

        var entry = GetKeyboardConfigEntry(WideKeyboardName);
        if (entry == null)
            entry = GetKeyboardConfigEntry(MiniKeyboardName);
        if (entry != null)
        {
            scale = entry->Scale;
            return true;
        }

        scale = DefaultKeyboardScale;
        return false;
    }

    // Sets the scale of both performance keyboards (Wide and mini). The open one changes at once; the closed one
    // gets the value in the game's saved window settings (AddonConfig), which the game applies when it opens.
    // False when nothing could be set: the keyboard is closed and the game has no saved value for it.
    public static bool SetKeyboardScale(float scale)
    {
        scale = Math.Clamp(scale, MinKeyboardScale, MaxKeyboardScale);
        var set = false;

        var openAddon = TryGetPerformanceWindow(out _, out var addon) ? addon : null;
        if (openAddon != null)
        {
            openAddon->SetScale(scale, true);
            set = true;
        }

        set |= SetKeyboardConfigScale(WideKeyboardName, scale, openAddon);
        set |= SetKeyboardConfigScale(MiniKeyboardName, scale, openAddon);
        return set;
    }

    // The game's "Assign all notes to keyboard" performance setting: on, the keyboard is the full one
    // (PerformanceModeWide); off, the one-octave mini one (PerformanceMode).
    public static bool TryGetKeyboardWideMode(out bool wide)
    {
        var module = GetPerformanceModule();
        wide = module != null && module->Settings1.HasFlag(PerformanceModule.PerformanceSetting1Flag.AssignAllNotesToKeyboard);
        return module != null;
    }

    // Sets "Assign all notes to keyboard"; the game saves it and uses it the next time the keyboard opens
    // (an open keyboard keeps its mode until then).
    public static bool SetKeyboardWideMode(bool wide)
    {
        var module = GetPerformanceModule();
        if (module == null)
            return false;

        const PerformanceModule.PerformanceSetting1Flag flag = PerformanceModule.PerformanceSetting1Flag.AssignAllNotesToKeyboard;
        var settings = wide ? module->Settings1 | flag : module->Settings1 & ~flag;
        if (settings == module->Settings1)
            return true;

        module->Settings1 = settings;
        module->HasChanges = true;
        return true;
    }

    private static PerformanceModule* GetPerformanceModule()
    {
        var uiModule = UIModule.Instance();
        return uiModule == null ? null : uiModule->GetPerformanceModule();
    }

    // The game's saved window settings of a keyboard; null when it has none yet.
    private static AddonConfigEntry* GetKeyboardConfigEntry(ReadOnlySpan<byte> addonName)
    {
        var config = AddonConfig.Instance();
        if (config == null || !config->IsLoaded || config->ActiveDataSet == null)
            return null;

        var entry = config->GetConfigEntryByAddonName(addonName);
        return entry != null && entry->HasValue ? entry : null;
    }

    private static bool SetKeyboardConfigScale(ReadOnlySpan<byte> addonName, float scale, AtkUnitBase* openAddon)
    {
        // the open keyboard saved its own value through SetScale
        if (openAddon != null && GetAddon(addonName) == openAddon)
            return false;

        var entry = GetKeyboardConfigEntry(addonName);
        if (entry == null)
            return false;

        entry->Scale = scale;
        AddonConfig.Instance()->HasChanges = true;
        return true;
    }

    public static bool GuitarSwitchTone(int tone) => FireCallback("PerformanceToneChange", [Int(0), Int(tone)]);

    public static bool BeginReadyCheck() => FireCallback("PerformanceMetronome", [Int(2), Bool(false)]);
    public static bool ConfirmBeginReadyCheck() => FireCallback("PerformanceReadyCheck", [Int(2)]);
    public static bool ConfirmReceiveReadyCheck() => FireCallback("PerformanceReadyCheckReceive", [Int(2)]);
    public static bool ConfirmSelectYesno() => FireCallback("SelectYesno", [Int(0)]);
}
