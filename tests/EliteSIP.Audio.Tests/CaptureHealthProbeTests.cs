namespace EliteSIP.Audio.Tests;

public sealed class CaptureHealthProbeTests
{
    [Theory]
    [InlineData(0, false, CaptureHealth.NoFrames)]
    [InlineData(0, true, CaptureHealth.NoFrames)]
    [InlineData(38400, false, CaptureHealth.DigitalSilence)]
    [InlineData(38400, true, CaptureHealth.Healthy)]
    public void Пустота_нули_и_сигнал_различаются(long frames, bool signal, CaptureHealth expected)
        => Assert.Equal(expected, CaptureHealthProbe.Classify(frames, signal));

    [Theory]
    [InlineData(CaptureHealth.NoFrames, true)]
    [InlineData(CaptureHealth.Hung, true)]
    [InlineData(CaptureHealth.DigitalSilence, false)]
    [InlineData(CaptureHealth.Healthy, false)]
    [InlineData(CaptureHealth.NoDevice, false)]
    [InlineData(CaptureHealth.Failed, false)]
    public void Ремонт_нужен_только_зависшей_гарнитуре(CaptureHealth health, bool repair)
        => Assert.Equal(repair, new CaptureProbeResult(health, "220 USB Headset", string.Empty).NeedsRepair);

    [Fact]
    public void Часы_тишины_после_сброса_не_выдают_накопленное()
    {
        var clock = new ReceiveOnlyClock(48000, 20);
        Assert.Equal(0, clock.Advance(900));
        clock.Reset();
        Assert.Equal(0, clock.Advance(900));
        Assert.Equal(1, clock.Advance(60));
    }
}
