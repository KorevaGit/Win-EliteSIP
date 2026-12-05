using NAudio.Wave;

namespace EliteSIP.Audio;

internal interface ISignalOutput : IDisposable
{
    public void Init(ISampleProvider provider);
    public void Play();
    public void Stop();
}

internal sealed class SignalOutput(WasapiPlayer player) : ISignalOutput
{
    public void Init(ISampleProvider provider) => player.Init(provider);
    public void Play() => player.Play();
    public void Stop() => player.Stop();
    public void Dispose() => player.Dispose();
}

internal sealed class WaveSignalOutput(int device) : ISignalOutput
{
    private readonly WaveOut _output = new() { DeviceNumber = device };

    public void Init(ISampleProvider provider) => _output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider16(provider));
    public void Play() => _output.Play();
    public void Stop() => _output.Stop();
    public void Dispose() => _output.Dispose();
}
