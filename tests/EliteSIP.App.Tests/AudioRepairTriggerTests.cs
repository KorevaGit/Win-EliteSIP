using EliteSIP.App.Shell;

namespace EliteSIP.App.Tests;

public sealed class AudioRepairTriggerTests
{
    [Fact]
    public async Task Будит_задачу_не_чаще_раза_в_две_минуты()
    {
        var now = new DateTimeOffset(2026, 12, 2, 9, 3, 0, TimeSpan.FromHours(3));
        int runs = 0;
        var trigger = new AudioRepairTrigger(_ => { }, () => now, () => { Interlocked.Increment(ref runs); return true; });

        Assert.True(trigger.Request("проверка вне звонка"));
        Assert.False(trigger.Request("звук не поднялся в звонке"));
        now += AudioRepairTrigger.MinimumGap;
        Assert.True(trigger.Request("микрофон не отдаёт звук в звонке"));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (Volatile.Read(ref runs) < 2 && DateTime.UtcNow < deadline) { await Task.Delay(10); }
        Assert.Equal(2, Volatile.Read(ref runs));
    }
}
