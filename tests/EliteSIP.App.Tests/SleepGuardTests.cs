using EliteSIP.App.Shell;
using EliteSIP.PanelLink;

namespace EliteSIP.App.Tests;

public sealed class SleepGuardTests
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

    [Theory]
    [InlineData("default", true, true, false)]
    [InlineData("always", true, false, true)]
    [InlineData("registered", false, false, false)]
    [InlineData("registered", false, true, true)]
    [InlineData("registered", true, true, false)]
    public void Учитывает_режим_из_Spark(string mode, bool offline, bool registered, bool hold)
    {
        Assert.Equal(hold, new SleepPolicy(mode).ShouldHold(offline, registered, new TimeOnly(12, 0)));
    }

    [Theory]
    [InlineData(21, 59, false)]
    [InlineData(22, 0, true)]
    [InlineData(2, 0, true)]
    [InlineData(6, 0, false)]
    public void Рабочее_время_может_переходить_через_полночь(int hour, int minute, bool hold)
    {
        var policy = new SleepPolicy("work_hours", new TimeOnly(22, 0), new TimeOnly(6, 0));
        Assert.True(policy.IsValid);
        Assert.Equal(hold, policy.ShouldHold(offlineByChoice: false, registered: false, new TimeOnly(hour, minute)));
    }

    [Fact]
    public void Запрещает_только_автоматический_сон_и_снимает_запрет_при_выходе()
    {
        var calls = new List<uint>();
        var guard = new SleepGuard(flags => { calls.Add(flags); return Continuous; }, _ => { });

        guard.Update(true);
        guard.Update(true);
        Assert.True(guard.IsHeld);

        guard.Dispose();
        Assert.False(guard.IsHeld);

        Assert.Equal([Continuous | SystemRequired, Continuous], calls);
    }

    [Fact]
    public void Не_беспокоить_разрешает_сон_и_возврат_на_линию_снова_запрещает()
    {
        var calls = new List<uint>();
        var guard = new SleepGuard(flags => { calls.Add(flags); return Continuous; }, _ => { });

        guard.Update(true);
        guard.Update(false);
        guard.Update(true);

        Assert.Equal([Continuous | SystemRequired, Continuous, Continuous | SystemRequired], calls);
    }

    [Fact]
    public void Отказ_системы_оставляет_прежнее_состояние_и_пишется_в_журнал()
    {
        var log = new List<string>();
        var guard = new SleepGuard(_ => 0, log.Add);

        guard.Update(true);

        Assert.False(guard.IsHeld);
        Assert.Single(log);
    }
}
