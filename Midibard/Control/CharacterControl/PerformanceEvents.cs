using System;

using Dalamud.Plugin.Services;

using MidiBard.Structs;

namespace MidiBard.Control.CharacterControl;

[AutoConstruct]
internal partial class PerformanceEvents : IFrameworkTickable, IDisposable
{
    private readonly Configuration _config;
    private readonly InstrumentSwitcher _instrumentSwitcher;
    private readonly IUiNavigator _ui;
    private bool inPerformanceMode { get; set; }

    private uint? savedFps;
    private uint? savedFpsInactive;
    private SettingsDisplayObjectLimit? savedDisplayObjectLimit;

    private void EnteringPerformance()
    {
        if (_config.AutoOpenPlayerWhenPerforming)
            if (!_instrumentSwitcher.SwitchingInstrument)
                _ui.OpenMainWindow(focus: false);

        // global settings with this character's exceptions
        var settings = PerformanceGameSettings.For(_config, DalamudApi.PlayerState.ContentId);

        // intentionally not restored: the AFK timer stays off so it does not start counting again
        if (settings.AutoSetOffAFKSwitchingTime)
        {
            GameSettingsManager.SetAutoAfkSwitchingTime(0);
        }

        if (settings.AutoSetFps)
        {
            savedFps = GameSettingsManager.GetFps();
            GameSettingsManager.SetFps(SettingsFps.Fps60);
        }

        if (settings.AutoSetLimitFpsWhenInactive)
        {
            savedFpsInactive = GameSettingsManager.GetFpsInactive();
            GameSettingsManager.SetFpsInactive(0);
        }

        if (settings.AutoSetDisplayObjectLimit)
        {
            savedDisplayObjectLimit = GameSettingsManager.GetDisplayObjectLimit();
            GameSettingsManager.SetDisplayObjectLimit(SettingsDisplayObjectLimit.Minimum);
        }
    }

    private void ExitingPerformance()
    {
        if (_config.AutoClosePlayerWhenPerforming)
            if (!_instrumentSwitcher.SwitchingInstrument)
                _ui.CloseMainWindow();

        RestoreGameSettings();
    }

    /// <summary>
    /// Puts back every setting changed on entering, whatever the options say now
    /// (an option turned off during the performance must not leave the game changed).
    /// </summary>
    private void RestoreGameSettings()
    {
        if (savedFps.HasValue)
        {
            GameSettingsManager.SetFps((SettingsFps)savedFps.Value);
            savedFps = null;
        }

        if (savedFpsInactive.HasValue)
        {
            GameSettingsManager.SetFpsInactive(savedFpsInactive.Value);
            savedFpsInactive = null;
        }

        if (savedDisplayObjectLimit.HasValue)
        {
            GameSettingsManager.SetDisplayObjectLimit(savedDisplayObjectLimit.Value);
            savedDisplayObjectLimit = null;
        }
    }

    /// <summary>Plugin unloaded (update, reload) during a performance: give the game its settings back.</summary>
    public void Dispose()
    {
        try
        {
            RestoreGameSettings();
        }
        catch (Exception ex)
        {
            DalamudApi.PluginLog.Warning(ex, "[PerformanceEvents] Could not restore the game settings on unload");
        }
    }

    public bool InPerformanceMode
    {
        set
        {
            if (value && !inPerformanceMode)
            {
                EnteringPerformance();
            }

            if (!value && inPerformanceMode)
            {
                ExitingPerformance();
            }

            inPerformanceMode = value;
        }
    }

    /// <summary>Tracks entering/leaving performance mode once per framework tick.</summary>
    public void Tick(IFramework framework)
    {
        InPerformanceMode = AgentPerformanceMode.IsInPerformanceMode;
    }
}
