using EliteSIP.Audio;
using EliteSIP.Lines;
using EliteSIP.MediaCore;

namespace EliteSIP.Lines.Tests;

/// <summary>
/// Медиа линии на настоящей сессии — без звуковой карты: тракт не
/// запускается, а сокет и согласование настоящие.
/// </summary>
public sealed class MediaSessionLineTests
{
    /// <summary>
    /// Свой диапазон портов: сборки тестов идут параллельно, а учёт занятых
    /// портов у каждой свой (см. MediaSessionTests).
    /// </summary>
    private const ushort PortRangeLower = 16900;
    private const ushort PortRangeUpper = 16960;

    [Fact]
    public void Ответ_на_повторное_предложение_станции_правит_прежнее_описание()
    {
        RtpPortReservation reservation = RtpPortReservation.Reserve(PortRangeLower, PortRangeUpper);
        SessionDescription local = SdpNegotiator.MakeOffer(
            "10.0.0.5",
            reservation.RtpPort,
            sessionId: 777,
            sessionVersion: 3);
        NegotiatedMedia negotiated = new(
            AudioCodec.Pcmu,
            0,
            "10.0.0.1",
            20000,
            TelephoneEvent.DefaultPayloadType,
            MediaDirection.SendRecv,
            20,
            MediaSecurity.None);

        using MediaSession session = new(negotiated, reservation);
        MediaSessionLine line = new(session, local);

        // Станция переносит поток на другое плечо и ставит на удержание. A-law
        // у неё первым, но µ-law тоже есть — кодек разговора менять незачем.
        SessionDescription reoffer = SdpNegotiator.MakeOffer(
            "10.0.0.2",
            30000,
            codecs: [AudioCodec.Pcma, AudioCodec.Pcmu],
            direction: MediaDirection.SendOnly);

        RemoteReofferAnswer answer = line.AnswerReoffer(reoffer.EncodedData());
        SessionDescription sent = SdpParser.Parse(answer.Answer.Span);

        // Та же сессия, выросшая версия, тот же порт: иначе chan_sip описание
        // не перечитает, а порт посреди диалога менять нельзя.
        Assert.Equal(777UL, sent.Origin.SessionId);
        Assert.Equal(4UL, sent.Origin.SessionVersion);
        Assert.Equal(reservation.RtpPort, sent.Audio?.Port);
        Assert.Equal("10.0.0.5", sent.Connection?.Address);

        Assert.Equal(AudioCodec.Pcmu, answer.Media.Codec);
        Assert.True(answer.Media.IsHeld);
        Assert.Equal(MediaRenegotiation.StreamRebuilt, answer.Outcome);

        // Главное — звук уходит на новое плечо, а не на прежний адрес.
        Assert.Equal("10.0.0.2", session.Negotiated?.RemoteAddress);
        Assert.Equal((ushort)30000, session.Negotiated?.RemotePort);
    }

    [Fact]
    public void Отказ_тракта_при_подъёме_звука_уходит_чинящему_а_не_роняет_линию()
    {
        RtpPortReservation reservation = RtpPortReservation.Reserve(PortRangeLower, PortRangeUpper);
        SessionDescription local = SdpNegotiator.MakeOffer("10.0.0.5", reservation.RtpPort);
        NegotiatedMedia negotiated = new(
            AudioCodec.Pcmu, 0, "10.0.0.1", 20000, TelephoneEvent.DefaultPayloadType,
            MediaDirection.SendRecv, 20, MediaSecurity.None);
        var engine = new FailingEngine();
        using var bus = new VoiceAudioBus(engine, _ => engine);
        using MediaSession session = new(negotiated, reservation, bus);
        VoiceAudioException? reported = null;

        var quiet = new MediaSessionLine(session, local, failure => reported = failure);
        quiet.ResumeAudio();
        Assert.Equal("гарнитура зависла", reported?.Message);
        Assert.False(quiet.OwnsAudio);

        var loud = new MediaSessionLine(session, local);
        Assert.Throws<VoiceAudioException>(loud.ResumeAudio);

        engine.Fails = false;
        quiet.ResumeAudio();
        Assert.True(quiet.OwnsAudio);
    }

    private sealed class FailingEngine : IVoiceAudioEngine
    {
        public bool Fails { get; set; } = true;
        public AudioLatencySnapshot Latency => default;
        public VoiceAudioHandlers Handlers { get; set; } = VoiceAudioHandlers.None;
        public void Reconfigure(VoiceAudioConfiguration configuration) { }
        public void Apply(VoiceAudioConfiguration configuration) { }
        public void Start() { if (Fails) { throw new VoiceAudioException("гарнитура зависла"); } }
        public void Stop() { }
        public void Restart(string reason) { }
        public void Dispose() { }
    }
}
