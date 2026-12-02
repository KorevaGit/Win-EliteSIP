using EliteSIP.App.Shell;

namespace EliteSIP.App.Tests;

public sealed class SleepGuardTests
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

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
