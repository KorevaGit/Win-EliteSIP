using EliteSIP.Audio;
using EliteSIP.MediaCore;

namespace AudioProbe;

internal static class WmmeProbe
{
    internal static int Run(int seconds)
    {
        foreach (var codec in new[] { AudioCodec.Pcma, AudioCodec.Pcmu, AudioCodec.G722 })
        {
            var configuration = new VoiceAudioConfiguration { Codec = codec };
            using var engine = new WmmeVoiceAudioEngine(configuration);
            var silence = new AudioFrameEncoder(codec).Encode(new short[configuration.SamplesPerFrame]);
            for (int cycle = 0; cycle < 5; cycle++)
            {
                int capture = 0, render = 0;
                engine.Handlers = new VoiceAudioHandlers
                {
                    EncodedFrame = _ => Interlocked.Increment(ref capture),
                    NeedsFrame = () => new PlaybackFrame(silence, false),
                    DecodedSamples = _ => Interlocked.Increment(ref render),
                    Diagnostic = Console.WriteLine,
                };
                engine.Start();
                Thread.Sleep(1500);
                engine.Stop();
                Console.WriteLine($"{codec} cycle={cycle + 1} capture={capture} render={render}");
                if (capture < 40 || render < 40) { return 1; }
            }
        }
        var microphone = CaptureHealthProbe.RunAsync(null, WindowsCaptureProcessing.Auto).GetAwaiter().GetResult();
        Console.WriteLine($"Microphone: {microphone.Health} ({microphone.Detail})");
        if (microphone.Health is not (CaptureHealth.Healthy or CaptureHealth.DigitalSilence)) { return 1; }

        using var signal = new SignalSoundPlayer(Console.WriteLine);
        signal.StartRingback(null, volume: 0);
        bool opened = SpinWait.SpinUntil(() => signal.IsOutputStarted, TimeSpan.FromSeconds(4));
        signal.StopRingback();
        return opened && VerifyLocalRtp(seconds) ? 0 : 1;
    }

    private static bool VerifyLocalRtp(int seconds)
    {
        const string address = "127.0.0.1";
        using var leftPort = RtpPortReservation.Reserve(40000, 40998, address);
        using var rightPort = RtpPortReservation.Reserve(40000, 40998, address);
        var config = new VoiceAudioConfiguration { Codec = AudioCodec.Pcma, PlaybackVolume = 0 };
        using var leftBus = new VoiceAudioBus(new WmmeVoiceAudioEngine(config), c => new WmmeVoiceAudioEngine(c));
        using var rightBus = new VoiceAudioBus(new WmmeVoiceAudioEngine(config), c => new WmmeVoiceAudioEngine(c));
        using var left = new MediaSession(new NegotiatedMedia(config.Codec, config.Codec.PayloadType(), address, rightPort.RtpPort),
            leftPort, leftBus, config);
        using var right = new MediaSession(new NegotiatedMedia(config.Codec, config.Codec.PayloadType(), address, leftPort.RtpPort),
            rightPort, rightBus, config);
        left.Start();
        right.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds / 2));
        left.SuspendAudio();
        Thread.Sleep(TimeSpan.FromMilliseconds(500));
        left.ResumeAudio();
        var leftBefore = left.Statistics.Received;
        var rightBefore = right.Statistics.Received;
        Thread.Sleep(TimeSpan.FromSeconds(seconds - seconds / 2));
        var minimum = (seconds - seconds / 2) * 45;
        bool resumed = left.Statistics.Received - leftBefore >= minimum
            && right.Statistics.Received - rightBefore >= minimum;
        Console.WriteLine(left.Summary());
        Console.WriteLine(right.Summary());
        return resumed;
    }
}
