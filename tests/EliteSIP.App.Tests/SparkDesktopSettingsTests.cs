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
    [Fact]
    public void SparkRenderingIsAppliedOnceAndLocalChoiceLastsUntilReassigned()
    {
        var settings = new PanelSettings { Mode = PanelMode.Managed, WorkplaceRendering = "software", WorkplaceRenderingAssignmentId = "r-1" };
        Assert.Equal("auto", settings.SelectedRendering);
        Assert.True(settings.ApplyRenderingAssignment());
        Assert.Equal("software", settings.SelectedRendering);

        settings.Rendering = "hardware";
        Assert.False(settings.ApplyRenderingAssignment());
        Assert.Equal("hardware", settings.SelectedRendering);

        settings.WorkplaceRenderingAssignmentId = "r-2";
        Assert.True(settings.ApplyRenderingAssignment());
        Assert.Equal("software", settings.SelectedRendering);

        settings.Mode = PanelMode.Manual;
        settings.WorkplaceRendering = "hardware";
        settings.WorkplaceRenderingAssignmentId = "r-3";
        Assert.False(settings.ApplyRenderingAssignment());
        Assert.Equal("software", settings.SelectedRendering);
    }

    [Fact]
    public void ReassigningRenderingChangesTheConfigFingerprint()
    {
        var config = new MachineConfig { InstallationID = "machine", Revision = 1,
            Desktop = new DesktopPolicy(null, null, Rendering: "software", RenderingAssignmentId: "r-1") };
        Assert.NotEqual(config.Fingerprint(), (config with { Desktop = config.Desktop! with { RenderingAssignmentId = "r-2" } }).Fingerprint());
        Assert.Null(DesktopPolicy.ValidRendering("gpu"));
        Assert.Equal("hardware", DesktopPolicy.ValidRendering("hardware"));
    }

    [Theory]
    [InlineData("auto", "PCI_VEN_1002&DEV_1638", new string[0], System.Windows.Interop.RenderMode.SoftwareOnly)]
    [InlineData("auto", "PCI_VEN_8086&DEV_9BC4", new string[0], System.Windows.Interop.RenderMode.Default)]
    [InlineData(null, null, new string[0], System.Windows.Interop.RenderMode.Default)]
    [InlineData("hardware", "PCI_VEN_1002&DEV_1638", new string[0], System.Windows.Interop.RenderMode.Default)]
    [InlineData("software", "PCI_VEN_8086&DEV_9BC4", new string[0], System.Windows.Interop.RenderMode.SoftwareOnly)]
    [InlineData("software", "PCI_VEN_8086&DEV_9BC4", new[] { "--hardware-rendering" }, System.Windows.Interop.RenderMode.Default)]
    [InlineData("hardware", "PCI_VEN_8086&DEV_9BC4", new[] { "--software-rendering" }, System.Windows.Interop.RenderMode.SoftwareOnly)]
    public void RenderingFollowsChoiceKeysAndGraphicsVendor(string? choice, string? deviceId, string[] args, System.Windows.Interop.RenderMode expected)
    {
        var adapter = deviceId is null ? null : new EliteSIP.App.Theme.DisplayAdapter("GPU", deviceId, "1.0");
        Assert.Equal(expected, EliteSIP.App.Theme.RenderingPolicy.Resolve(choice, args, adapter));
    }
}
