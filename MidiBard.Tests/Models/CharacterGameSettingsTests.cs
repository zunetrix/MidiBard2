namespace MidiBard.Tests.Models;

public class CharacterGameSettingsTests
{
    private static readonly PerformanceGameSettings Global = new(
        AutoSetOffAFKSwitchingTime: true, AutoSetFps: true, AutoSetLimitFpsWhenInactive: false, AutoSetDisplayObjectLimit: true);

    [Fact]
    public void Resolve_CharacterWithoutExceptions_UsesGlobal()
    {
        var characters = new[] { new CharacterGameSettings { Cid = 2, AutoSetFps = false } };

        CharacterGameSettings.Resolve(Global, characters, cid: 1).ShouldBe(Global);
        CharacterGameSettings.Resolve(Global, null, cid: 1).ShouldBe(Global);
    }

    [Fact]
    public void Resolve_Exceptions_OverrideOnlyTheirSettings()
    {
        var characters = new[]
        {
            new CharacterGameSettings { Cid = 1, AutoSetFps = false, AutoSetLimitFpsWhenInactive = true },
        };

        CharacterGameSettings.Resolve(Global, characters, cid: 1).ShouldBe(Global with
        {
            AutoSetFps = false,
            AutoSetLimitFpsWhenInactive = true,
        });
    }

    [Fact]
    public void HasOverrides_OnlyWhenAValueIsSet()
    {
        var entry = new CharacterGameSettings { Cid = 1 };
        entry.HasOverrides.ShouldBeFalse();

        entry.AutoSetDisplayObjectLimit = false;
        entry.HasOverrides.ShouldBeTrue();
    }
}
