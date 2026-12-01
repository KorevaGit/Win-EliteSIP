using EliteSIP.Updater;

namespace EliteSIP.Updater.Tests;

public sealed class LaunchPolicyTests
{
    private static Consent Given(TimeSpan ago) => new(new Version(1, 0, 11), DateTime.UtcNow - ago);

    [Fact]
    public void Закрытый_софтфон_без_согласия_не_поднимается()
        => Assert.False(LaunchPolicy.ShouldLaunchAfterInstall(false, null));

    [Fact]
    public void Открытый_софтфон_поднимается()
        => Assert.True(LaunchPolicy.ShouldLaunchAfterInstall(true, null));

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void Согласие_значит_софтфон_был_открыт_и_ушёл_ради_установки(int minutesAgo)
        => Assert.True(LaunchPolicy.ShouldLaunchAfterInstall(false, Given(TimeSpan.FromMinutes(minutesAgo))));
}
