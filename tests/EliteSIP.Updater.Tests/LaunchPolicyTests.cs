using EliteSIP.Updater;

namespace EliteSIP.Updater.Tests;

public sealed class LaunchPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static Consent Given(TimeSpan ago) => new(new Version(1, 0, 10), Now - ago);

    [Fact]
    public void Закрытый_софтфон_без_согласия_не_поднимается()
        => Assert.False(LaunchPolicy.ShouldLaunchAfterInstall(false, null, Now));

    [Fact]
    public void Открытый_софтфон_поднимается()
        => Assert.True(LaunchPolicy.ShouldLaunchAfterInstall(true, null, Now));

    [Fact]
    public void Свежее_согласие_значит_софтфон_закрылся_ради_установки()
        => Assert.True(LaunchPolicy.ShouldLaunchAfterInstall(false, Given(TimeSpan.FromSeconds(20)), Now));

    [Theory]
    [InlineData(10)]
    [InlineData(-1)]
    public void Старое_или_будущее_согласие_закрытый_софтфон_не_поднимает(int minutesAgo)
        => Assert.False(LaunchPolicy.ShouldLaunchAfterInstall(false, Given(TimeSpan.FromMinutes(minutesAgo)), Now));
}
