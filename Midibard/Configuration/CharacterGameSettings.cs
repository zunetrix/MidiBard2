using System.Collections.Generic;
using System.Linq;

namespace MidiBard;

/// <summary>Which game settings MidiBard changes while performing (restored when the performance ends).</summary>
public readonly record struct PerformanceGameSettings(
    bool AutoSetOffAFKSwitchingTime,
    bool AutoSetFps,
    bool AutoSetLimitFpsWhenInactive,
    bool AutoSetDisplayObjectLimit)
{
    /// <summary>The four settings as set globally in the configuration.</summary>
    public static PerformanceGameSettings Global(Configuration config) => new(
        config.AutoSetOffAFKSwitchingTime, config.AutoSetFps, config.AutoSetLimitFpsWhenInactive, config.AutoSetDisplayObjectLimit);

    /// <summary>The settings that apply to the character <paramref name="cid"/>: global, with its exceptions.</summary>
    public static PerformanceGameSettings For(Configuration config, ulong cid) =>
        CharacterGameSettings.Resolve(Global(config), config.CharacterGameSettings, cid);
}

/// <summary>
/// Per-character exceptions to the global performance game settings, keyed by ContentId.
/// A null value follows the global setting. Kept apart from <see cref="EnsembleMemberConfig"/>: linking
/// ensemble members drops the linked member's config, these exceptions must survive it.
/// </summary>
public class CharacterGameSettings
{
    public ulong Cid;
    public string Name = string.Empty;

    public bool? AutoSetOffAFKSwitchingTime;
    public bool? AutoSetFps;
    public bool? AutoSetLimitFpsWhenInactive;
    public bool? AutoSetDisplayObjectLimit;

    public bool HasOverrides =>
        AutoSetOffAFKSwitchingTime.HasValue || AutoSetFps.HasValue
        || AutoSetLimitFpsWhenInactive.HasValue || AutoSetDisplayObjectLimit.HasValue;

    /// <summary>The global settings with this character's exceptions applied.</summary>
    public PerformanceGameSettings ApplyTo(PerformanceGameSettings global) => new(
        AutoSetOffAFKSwitchingTime ?? global.AutoSetOffAFKSwitchingTime,
        AutoSetFps ?? global.AutoSetFps,
        AutoSetLimitFpsWhenInactive ?? global.AutoSetLimitFpsWhenInactive,
        AutoSetDisplayObjectLimit ?? global.AutoSetDisplayObjectLimit);

    /// <summary>Global settings, overridden by the exceptions of <paramref name="cid"/> when it has any.</summary>
    public static PerformanceGameSettings Resolve(PerformanceGameSettings global, IEnumerable<CharacterGameSettings>? characters, ulong cid)
    {
        var character = characters?.FirstOrDefault(c => c.Cid == cid);
        return character?.ApplyTo(global) ?? global;
    }
}
