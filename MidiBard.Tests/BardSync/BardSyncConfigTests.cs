using MidiBard.Tests.Infrastructure;

using Newtonsoft.Json;

using Shouldly;

namespace MidiBard.Tests.BardSync;

/// <summary>Configs saved when Bard Sync was called Solo Sync.</summary>
public class BardSyncConfigTests
{
    static BardSyncConfigTests() => DalamudTestSetup.Initialize();

    [Fact]
    public void Settings_saved_with_the_old_name_are_kept()
    {
        var config = Load("""{ "SoloSyncSongFolder": "D:\\songs", "SoloSyncReceiveSongs": false }""");

        config.BardSyncSongFolder.ShouldBe("D:\\songs");
        config.BardSyncReceiveSongs.ShouldBeFalse();
    }

    [Fact]
    public void The_old_names_are_not_saved_again()
    {
        var json = JsonConvert.SerializeObject(Load("""{ "SoloSyncSongFolder": "D:\\songs", "SoloSyncReceiveSongs": false }"""));

        json.ShouldNotContain("SoloSync");
        json.ShouldContain("BardSyncSongFolder");
    }

    [Fact]
    public void A_config_with_the_new_names_does_not_change()
    {
        var config = Load("""{ "BardSyncSongFolder": "D:\\new", "BardSyncReceiveSongs": false }""");

        config.BardSyncSongFolder.ShouldBe("D:\\new");
        config.BardSyncReceiveSongs.ShouldBeFalse();
    }

    private static Configuration Load(string json)
    {
        var config = JsonConvert.DeserializeObject<Configuration>(json)!;
        config.Migrate();
        return config;
    }
}
