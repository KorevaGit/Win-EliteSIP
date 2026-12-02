using EliteSIP.App.Settings;
using EliteSIP.App.Shell;

namespace EliteSIP.App.Tests;

public sealed class AudioRecoveryRoutingTests
{
    [Fact]
    public void Новый_вызов_получает_486_только_при_включённой_настройке_и_до_конца_ремонта()
    {
        Assert.False(new AppSettings().Audio.RejectIncomingDuringAudioRecovery);
        Assert.False(PhoneService.ShouldRejectDuringAudioRecovery(false, [15_000], 10_000));
        Assert.True(PhoneService.ShouldRejectDuringAudioRecovery(true, [0, 15_000], 10_000));
        Assert.False(PhoneService.ShouldRejectDuringAudioRecovery(true, [0, 15_000], 15_000));
        Assert.False(PhoneService.ShouldRejectDuringAudioRecovery(true, [], 10_000));
    }
}
