using EliteSIP.App.Shell;
using EliteSIP.Audio;

namespace EliteSIP.App.Tests;

public sealed class AudioHealthWatchTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 8, 54, 0, TimeSpan.FromHours(3));

    private sealed class Harness : IDisposable
    {
        public bool Busy;
        public CaptureHealth Next = CaptureHealth.Healthy;
        public int Probes;
        public readonly List<CaptureProbeResult> Results = [];
        public readonly AudioHealthWatch Watch;

        public Harness() => Watch = new AudioHealthWatch(
            () => Busy,
            () => (null, WindowsCaptureProcessing.Auto),
            Results.Add,
            _ => { },
            action => action(),
            (_, _) => { Probes++; return Task.FromResult(new CaptureProbeResult(Next, "Микрофон (5- 220 USB Headset)", string.Empty)); },
            Start);

        public void Dispose() => Watch.Dispose();
    }

    [Fact]
    public async Task Не_проверяет_раньше_задержки_запуска_и_во_время_звонка()
    {
        using var harness = new Harness();
        await harness.Watch.TickAsync(Start + TimeSpan.FromSeconds(5));
        Assert.Equal(0, harness.Probes);

        harness.Busy = true;
        await harness.Watch.TickAsync(Start + AudioHealthWatch.StartupDelay);
        Assert.Equal(0, harness.Probes);

        harness.Busy = false;
        await harness.Watch.TickAsync(Start + AudioHealthWatch.StartupDelay);
        Assert.Equal(1, harness.Probes);
    }

    [Fact]
    public async Task Зависшую_гарнитуру_перепроверяет_часто_а_исправную_раз_в_десять_минут()
    {
        using var harness = new Harness { Next = CaptureHealth.NoFrames };
        var first = Start + AudioHealthWatch.StartupDelay;
        await harness.Watch.TickAsync(first);
        Assert.True(harness.Results[^1].NeedsRepair);
        Assert.Equal(first + AudioHealthWatch.TroubleInterval, harness.Watch.NextCheck);

        harness.Next = CaptureHealth.Healthy;
        var second = first + AudioHealthWatch.TroubleInterval;
        await harness.Watch.TickAsync(second);
        Assert.False(harness.Results[^1].NeedsRepair);
        Assert.Equal(second + AudioHealthWatch.IdleInterval, harness.Watch.NextCheck);
    }

    [Fact]
    public async Task Тишина_запасного_микрофона_попадает_в_журнал_без_ремонта_гарнитуры()
    {
        var log = new List<string>();
        var results = new List<CaptureProbeResult>();
        using var watch = new AudioHealthWatch(
            () => false, () => ("usb", WindowsCaptureProcessing.Auto), results.Add, log.Add, action => action(),
            (_, _) => Task.FromResult(new CaptureProbeResult(CaptureHealth.Healthy, "USB", "", "usb")), Start,
            _ => Task.FromResult<CaptureProbeResult?>(new(CaptureHealth.DigitalSilence, "Realtek", "", "realtek")));

        await watch.TickAsync(Start + AudioHealthWatch.StartupDelay);

        Assert.False(Assert.Single(results).NeedsRepair);
        Assert.Contains(log, message => message.Contains("Realtek") && message.Contains("отдаёт тишину"));
    }

    [Fact]
    public async Task Пробуждение_ускоряет_проверку_но_не_откладывает_её()
    {
        using var harness = new Harness();
        await harness.Watch.TickAsync(Start + AudioHealthWatch.StartupDelay);
        var wake = Start + TimeSpan.FromMinutes(2);

        harness.Watch.RequestSoon("машина проснулась", wake);
        Assert.Equal(wake + AudioHealthWatch.Settle, harness.Watch.NextCheck);

        harness.Watch.RequestSoon("сменились устройства", wake + TimeSpan.FromMinutes(1));
        Assert.Equal(wake + AudioHealthWatch.Settle, harness.Watch.NextCheck);
    }
}
