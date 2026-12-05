using EliteSIP.App.Settings;
using EliteSIP.PanelLink;

namespace EliteSIP.App.Tests;

public sealed class SparkDesktopSettingsTests
{
    [Fact]
    public void ReassigningTheSameModeChangesTheConfigFingerprint()
    {
        var config = new MachineConfig { InstallationID = "machine", Revision = 1,
            Desktop = new DesktopPolicy("wmme", null, "command-1") };
        var reassigned = config with { Desktop = new DesktopPolicy("wmme", null, "command-2") };
        Assert.NotEqual(config.Fingerprint(), reassigned.Fingerprint());
    }

    [Fact]
    public void SparkAssignmentSurvivesLocalChangesAndCanBeReissued()
    {
        var settings = new PanelSettings { Mode = PanelMode.Managed, PresetID = "office",
            AppliedRevision = 1, PresetAudioBackend = "wmme" };
        Assert.True(settings.ApplyAudioAssignment());
        Assert.Equal("wmme", settings.SelectedAudioBackend);

        settings.AudioBackend = "wasapi";
        settings.AppliedRevision++;
        Assert.False(settings.ApplyAudioAssignment());
        Assert.Equal("wasapi", settings.SelectedAudioBackend);

        settings.WorkplaceAudioBackend = "wmme";
        settings.WorkplaceAudioAssignmentId = "command-1";
        Assert.True(settings.ApplyAudioAssignment());

        settings.AudioBackend = "wasapi";
        Assert.False(settings.ApplyAudioAssignment());
        settings.WorkplaceAudioAssignmentId = "command-2";
        Assert.True(settings.ApplyAudioAssignment());
        Assert.Equal("wmme", settings.SelectedAudioBackend);
    }

    [Fact]
    public void WorkplaceSettingsTakePriorityOverPresetInManagedMode()
    {
        var settings = new PanelSettings { Mode = PanelMode.Managed, PresetAudioBackend = "wmme",
            WorkplaceAudioBackend = "wasapi", PresetWallpaper = new string('a', 64), WorkplaceWallpaper = new string('b', 64) };
        Assert.Equal("wasapi", settings.EffectiveAudioBackend);
        Assert.Equal(new string('b', 64), settings.EffectiveWallpaper);
        settings.WorkplaceAudioBackend = null;
        Assert.Equal("wmme", settings.EffectiveAudioBackend);
        settings.Mode = PanelMode.Manual;
        Assert.Null(settings.EffectiveAudioBackend);
        Assert.Null(settings.EffectiveWallpaper);
    }

    [Fact]
    public void ApplyingSparkWallpaperConsumesDefaultAndSelectsWallpaperColors()
    {
        var appearance = new AppearanceSettings { ThemeChosenByUser = true, Theme = EliteSIP.App.Theme.Appearance.Dark };
        appearance.ApplySparkWallpaper("spark.png");
        Assert.True(appearance.SparkWallpaperHandled);
        Assert.Equal("spark.png", appearance.BackgroundImagePath);
        Assert.Equal(EliteSIP.App.Theme.Appearance.Wallpaper, appearance.Theme);
    }

    [Fact]
    public void ResetBackgroundPreventsSparkFromApplyingAnotherDefault()
    {
        var appearance = new AppearanceSettings { BackgroundImagePath = "example.png" };
        appearance.ResetBackground();
        Assert.True(appearance.SparkWallpaperHandled);
        Assert.False(appearance.HasBackgroundImage);
    }

    [Fact]
    public void SparkRemovalPreservesLocalWallpaperAndRemovesItsOwn()
    {
        var appearance = new AppearanceSettings { BackgroundImagePath = "user.png" };
        Assert.False(appearance.RemoveSparkWallpaper());
        Assert.Equal("user.png", appearance.BackgroundImagePath);

        appearance.ApplySparkWallpaper(EliteSIP.App.Theme.BackgroundImages.SparkPath);
        appearance.BackgroundBrightness = 71;
        Assert.True(appearance.RemoveSparkWallpaper());
        Assert.Equal(71, appearance.BackgroundBrightness);
        Assert.False(appearance.HasBackgroundImage);
        Assert.True(appearance.SparkWallpaperHandled);
        Assert.Equal(EliteSIP.App.Theme.Appearance.System, appearance.Theme);
    }

    [Fact]
    public void DesktopPolicyRejectsUnrecognizedAudioAndWallpaperValues()
    {
        Assert.Null(DesktopPolicy.ValidBackend("custom"));
        Assert.Null(DesktopPolicy.ValidWallpaper("../custom"));
        Assert.Equal("remove", DesktopPolicy.ValidWallpaper("remove"));
        Assert.Equal("wmme", DesktopPolicy.ValidBackend("wmme"));
        Assert.Equal(new string('b', 64), DesktopPolicy.ValidWallpaper(new string('b', 64)));
    }
}
