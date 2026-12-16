using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Core.Tests;

public class FeatureSwitchTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"d2a-{Guid.NewGuid():N}", "features.json");

    [Fact]
    public void Everything_is_on_by_default()
    {
        var switches = new FeatureSwitches();

        Assert.All(FeatureSwitches.All, f => Assert.True(switches.IsOn(f.Key)));
    }

    [Fact]
    public void Settings_defaults_apply_until_the_file_says_otherwise()
    {
        var path = TempFile();
        var defaults = new Dictionary<string, bool> { [Feature.LiveTips] = false };

        Assert.False(new FeatureSwitches(path, defaults).IsOn(Feature.LiveTips));

        new FeatureSwitches(path, defaults).Set(Feature.LiveTips, true);
        Assert.True(new FeatureSwitches(path, defaults).IsOn(Feature.LiveTips));
    }

    [Fact]
    public void Choices_are_saved_and_unknown_keys_refused()
    {
        var path = TempFile();
        var switches = new FeatureSwitches(path);

        Assert.True(switches.Set(Feature.ScreenItems, false));
        Assert.False(switches.Set("nothing", false));

        var reloaded = new FeatureSwitches(path);
        Assert.False(reloaded.IsOn(Feature.ScreenItems));
        Assert.True(reloaded.IsOn(Feature.Picks));
        Assert.DoesNotContain("nothing", reloaded.Snapshot().Keys);
    }

    [Fact]
    public void A_broken_file_means_the_defaults()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");

        Assert.True(new FeatureSwitches(path).IsOn(Feature.Picks));
    }

    [Fact]
    public void Feature_keys_are_unique()
    {
        Assert.Equal(FeatureSwitches.All.Count, FeatureSwitches.All.Select(f => f.Key).Distinct().Count());
    }
}
