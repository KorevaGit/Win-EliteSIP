namespace EliteSIP.Audio.Tests;

/// <summary>
/// Зависший подъём тракта: шесть минут на EEJ9SOD 1 декабря 2026, все звонки
/// за ним — без звука.
/// </summary>
public sealed class VoiceAudioBusDeadlineTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(200);

    [Fact]
    public void PendingStartsKeepBothRoutesProtectedUntilCleanup()
    {
        using var release = new ManualResetEventSlim();
        var first = new FakeVoiceAudioEngine { BeforeStart = () => release.Wait() };
        var second = new FakeVoiceAudioEngine { BeforeStart = () => release.Wait() };
        var unused = new FakeVoiceAudioEngine();
        int replacements = 0;
        using var bus = new VoiceAudioBus(first, _ => replacements++ == 0 ? second : unused, startDeadline: Deadline);

        void Claim(string input, string output) => bus.Claim(
            AudioOwnerToken.New(),
            new VoiceAudioConfiguration { InputDeviceId = input, OutputDeviceId = output },
            new VoiceAudioHandlers());

        try
        {
            Assert.Throws<VoiceAudioException>(() => Claim("capture-a", "render-a"));
            Assert.Throws<VoiceAudioException>(() => Claim("CAPTURE-A", "different-render"));
            Assert.Equal(0, second.StartCount);
            Assert.Throws<VoiceAudioException>(() => Claim("capture-b", "render-b"));
            Assert.Throws<VoiceAudioException>(() => Claim("different-capture", "render-a"));
            Assert.Throws<VoiceAudioException>(() => Claim("different-capture", "render-b"));
            Assert.Equal(0, unused.StartCount);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Зависший_подъём_отказывает_в_срок_а_следующие_сразу_и_не_ждут_его()
    {
        using var release = new ManualResetEventSlim();
        var hung = new FakeVoiceAudioEngine { BeforeStart = () => release.Wait() };
        var replacement = new FakeVoiceAudioEngine();
        using var bus = new VoiceAudioBus(hung, _ => replacement, startDeadline: Deadline);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<VoiceAudioException>(() => bus.Claim(AudioOwnerToken.New(), new VoiceAudioConfiguration(), new VoiceAudioHandlers()));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        Assert.True(bus.IsDeviceHung);
        Assert.False(bus.IsBusy);
        Assert.Same(VoiceAudioHandlers.None, hung.Handlers);

        clock.Restart();
        Assert.Throws<VoiceAudioException>(() => bus.Claim(AudioOwnerToken.New(), new VoiceAudioConfiguration(), new VoiceAudioHandlers()));
        Assert.True(clock.Elapsed < Deadline);
        Assert.Equal(0, replacement.StartCount);

        release.Set();
        Assert.True(await WaitUntilAsync(() => hung.DisposeCount == 1 && !bus.IsDeviceHung));

        var token = AudioOwnerToken.New();
        bus.Claim(token, new VoiceAudioConfiguration(), new VoiceAudioHandlers());
        Assert.True(bus.IsOwner(token));
        Assert.Equal(1, replacement.StartCount);
    }

    [Fact]
    public void Пока_гарнитура_висит_запасные_устройства_поднимаются()
    {
        using var release = new ManualResetEventSlim();
        var hung = new FakeVoiceAudioEngine { BeforeStart = () => release.Wait() };
        var replacement = new FakeVoiceAudioEngine();
        using var bus = new VoiceAudioBus(hung, _ => replacement, startDeadline: Deadline);
        try
        {
            Assert.Throws<VoiceAudioException>(() => bus.Claim(AudioOwnerToken.New(), new VoiceAudioConfiguration(), new VoiceAudioHandlers()));
            Assert.Throws<VoiceAudioException>(() => bus.Claim(AudioOwnerToken.New(), new VoiceAudioConfiguration(), new VoiceAudioHandlers()));

            var token = AudioOwnerToken.New();
            bus.Claim(token, new VoiceAudioConfiguration { InputDeviceId = "rt-in", OutputDeviceId = "rt-out" }, new VoiceAudioHandlers());

            Assert.True(bus.IsOwner(token));
            Assert.True(bus.IsDeviceHung);
            Assert.Equal("rt-in", replacement.LastConfiguration?.InputDeviceId);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Зависший_возврат_на_гарнитуру_сохраняет_рабочий_запасной_тракт()
    {
        using var release = new ManualResetEventSlim();
        var fallback = new FakeVoiceAudioEngine();
        var hung = new FakeVoiceAudioEngine { BeforeStart = () => release.Wait() };
        var headset = new FakeVoiceAudioEngine();
        int created = 0;
        using var bus = new VoiceAudioBus(fallback, _ => created++ == 0 ? hung : headset, startDeadline: Deadline);
        var token = AudioOwnerToken.New();
        var handlers = new VoiceAudioHandlers();
        var route = new VoiceAudioConfiguration { InputDeviceId = "headset", OutputDeviceId = "headset-out" };
        bus.Claim(token, new VoiceAudioConfiguration { InputDeviceId = "fallback" }, handlers);

        try
        {
            Assert.Throws<VoiceAudioException>(() => bus.TrySwitchRoute(token, route, handlers));
            Assert.True(bus.IsOwner(token));
            Assert.Same(handlers, fallback.Handlers);
            Assert.Same(VoiceAudioHandlers.None, hung.Handlers);
            Assert.False(bus.TrySwitchRoute(token, route, handlers));
        }
        finally { release.Set(); }

        Assert.True(await WaitUntilAsync(() => !bus.IsDeviceHung));
        Assert.True(bus.TrySwitchRoute(token, route, handlers));
        Assert.Same(handlers, headset.Handlers);
        Assert.Same(VoiceAudioHandlers.None, fallback.Handlers);
    }

    [Fact]
    public void Обычный_подъём_укладывается_в_срок_и_берёт_тракт()
    {
        var engine = new FakeVoiceAudioEngine();
        using var bus = new VoiceAudioBus(engine, _ => new FakeVoiceAudioEngine(), startDeadline: Deadline);
        var token = AudioOwnerToken.New();

        bus.Claim(token, new VoiceAudioConfiguration(), new VoiceAudioHandlers());

        Assert.True(bus.IsOwner(token));
        Assert.False(bus.IsDeviceHung);
        Assert.Equal(1, engine.StartCount);
    }

    [Fact]
    public void Отказ_драйвера_в_срок_доходит_как_есть()
    {
        var engine = new FakeVoiceAudioEngine { StartFailure = new VoiceAudioException("нет устройства воспроизведения") };
        using var bus = new VoiceAudioBus(engine, _ => new FakeVoiceAudioEngine(), startDeadline: Deadline);

        var failure = Assert.Throws<VoiceAudioException>(() => bus.Claim(AudioOwnerToken.New(), new VoiceAudioConfiguration(), new VoiceAudioHandlers()));

        Assert.Equal("нет устройства воспроизведения", failure.Message);
        Assert.False(bus.IsDeviceHung);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) { return true; }
            await Task.Delay(20);
        }

        return condition();
    }
}
