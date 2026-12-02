namespace EliteSIP.Audio.Tests;

public sealed class AudioFallbackTests
{
    private static AudioDevice Device(string id, string name, AudioDeviceDirection direction, AudioTransport transport,
        AudioDeviceAvailability availability = AudioDeviceAvailability.Active) =>
        new(id, name, direction, transport, transport.ToString(), availability, 2, 48000, true);

    private static readonly AudioDevice HeadsetMic = Device("hs-in", "Микрофон (5- 220 USB Headset)", AudioDeviceDirection.Capture, AudioTransport.Usb);
    private static readonly AudioDevice RealtekMic = Device("rt-in", "Микрофон (Realtek(R) Audio)", AudioDeviceDirection.Capture, AudioTransport.BuiltIn);
    private static readonly AudioDevice Webcam = Device("cam", "Микрофон (HD Pro Webcam C920)", AudioDeviceDirection.Capture, AudioTransport.BuiltIn);
    private static readonly AudioDevice HeadsetOut = Device("hs-out", "Наушники гарнитуры (5- 220 USB Headset)", AudioDeviceDirection.Render, AudioTransport.Usb);
    private static readonly AudioDevice Monitor = Device("hdmi", "HTM24OP100 (Аудио Intel(R) для дисплеев)", AudioDeviceDirection.Render, AudioTransport.Hdmi);
    private static readonly AudioDevice Speakers = Device("rt-out", "Колонки (Realtek(R) Audio)", AudioDeviceDirection.Render, AudioTransport.BuiltIn);

    [Fact]
    public void Запасной_звук_встроенная_карта_а_не_монитор_и_не_другая_USB()
    {
        var choice = AudioFallback.Pick([HeadsetMic, RealtekMic], [Monitor, HeadsetOut, Speakers]);

        Assert.Equal("rt-in", choice?.Capture.Id);
        Assert.Equal("rt-out", choice?.Render.Id);
    }

    [Fact]
    public void Без_встроенного_микрофона_или_вывода_запасного_нет()
    {
        Assert.Null(AudioFallback.Pick([HeadsetMic], [Speakers]));
        Assert.Null(AudioFallback.Pick([RealtekMic], [Monitor, HeadsetOut]));
        Assert.Null(AudioFallback.Pick([Webcam], [Speakers]));
    }

    [Fact]
    public void Невоткнутые_колонки_не_берутся()
        => Assert.Null(AudioFallback.Pick([RealtekMic],
            [Device("rt-out", "Колонки (Realtek(R) Audio)", AudioDeviceDirection.Render, AudioTransport.BuiltIn, AudioDeviceAvailability.Unplugged)]));
}
