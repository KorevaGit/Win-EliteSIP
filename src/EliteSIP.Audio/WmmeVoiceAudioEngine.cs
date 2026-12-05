using System.Runtime.InteropServices;
using EliteSIP.MediaCore;
using NAudio.Wave;

namespace EliteSIP.Audio;

/// <summary>Full-duplex WinMM transport. Each call owns its native buffers and codec state.</summary>
public sealed class WmmeVoiceAudioEngine(VoiceAudioConfiguration initial) : IVoiceAudioEngine
{
    private volatile VoiceAudioConfiguration _configuration = initial;
    private readonly Lock _control = new();
    private Session? _session;
    private volatile VoiceAudioHandlers _handlers = VoiceAudioHandlers.None;
    private bool _disposed;

    public VoiceAudioHandlers Handlers { get => _handlers; set => _handlers = value; }
    private const int BufferMilliseconds = 20;
    private const int BufferCount = 3;

    public AudioLatencySnapshot Latency => new(BufferMilliseconds * BufferCount, BufferMilliseconds * BufferCount);
    public AudioLevels TakeLevels() => Volatile.Read(ref _session)?.TakeLevels() ?? default;

    public void Reconfigure(VoiceAudioConfiguration configuration)
    {
        lock (_control)
        {
            if (_session is not null) { throw new InvalidOperationException("WMME is running"); }
            _configuration = configuration;
        }
    }

    public void Apply(VoiceAudioConfiguration configuration)
    {
        lock (_control)
        {
            if (_configuration == configuration) { return; }
            var gainsOnly = _configuration with
            {
                MicrophoneGain = configuration.MicrophoneGain,
                PlaybackVolume = configuration.PlaybackVolume,
                ReceiveGainControl = configuration.ReceiveGainControl,
            };
            if (gainsOnly == configuration)
            {
                _configuration = configuration;
                return;
            }

            bool running = _session is not null;
            Stop();
            _configuration = configuration;
            if (running) { Start(); }
        }
    }

    public void Start()
    {
        lock (_control)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null) { return; }
            if (_configuration.SamplesPerFrame <= 0) { throw new VoiceAudioException("WMME: invalid packet duration"); }
            var session = new Session(this, _configuration);
            try
            {
                session.Open();
                Volatile.Write(ref _session, session);
            }
            catch (Exception error) when (AudioWorkerBoundary.IsRecoverableManaged(error))
            {
                session.Dispose();
                if (error is VoiceAudioException) { throw; }
                throw new VoiceAudioException($"WMME: не удалось открыть тракт ({error.Message})", error);
            }
        }
    }

    public void Stop()
    {
        lock (_control) { Interlocked.Exchange(ref _session, null)?.Dispose(); }
    }

    public void Restart(string reason)
    {
        lock (_control)
        {
            if (_session is null) { return; }
            Handlers.Diagnostic?.Invoke($"WMME: повторное открытие ({reason})");
            Stop();
            Start();
        }
    }

    public void Dispose()
    {
        lock (_control) { _disposed = true; Stop(); }
    }

    public static string? ManagedBackend { get; set; }

    public static bool IsSelected => string.Equals(Environment.GetEnvironmentVariable("ELITESIP_AUDIO_BACKEND") ?? ManagedBackend,
        "wmme", StringComparison.OrdinalIgnoreCase);

    internal static int Device(string? id, AudioDeviceDirection direction)
    {
        var endpoint = id is null ? AudioDeviceCatalog.Default(direction) : AudioDeviceCatalog.Find(id, direction);
        if (endpoint is null) { throw new VoiceAudioException($"WMME: устройство {direction} недоступно"); }
        bool input = direction == AudioDeviceDirection.Capture;
        int count = input ? WaveIn.DeviceCount : WaveOut.DeviceCount;
        for (int index = 0; index < count; index++)
        {
            if (string.Equals(endpoint.Id, WaveEndpointId(index, input), StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }
        throw new VoiceAudioException($"WMME: не удалось сопоставить устройство {endpoint.Name}");
    }

    private static unsafe string? WaveEndpointId(int index, bool input)
    {
        const uint queryIdSize = 0x0812;
        const uint queryId = 0x0811;
        uint size = 0;
        uint Message(uint message, nint first, nuint second) => input
            ? WaveInMessage(index, message, first, second)
            : WaveOutMessage(index, message, first, second);

        if (Message(queryIdSize, (nint)(&size), 0) != 0 || size is < 2 or > 4096 || size % 2 != 0)
        {
            return null;
        }

        Span<char> buffer = stackalloc char[(int)size / 2];
        fixed (char* ptr = buffer)
        {
            return Message(queryId, (nint)ptr, size) == 0 ? buffer.TrimEnd('\0').ToString() : null;
        }
    }

    [DllImport("winmm.dll", EntryPoint = "waveInMessage", ExactSpelling = true)]
    private static extern uint WaveInMessage(nint device, uint message, nint first, nuint second);

    [DllImport("winmm.dll", EntryPoint = "waveOutMessage", ExactSpelling = true)]
    private static extern uint WaveOutMessage(nint device, uint message, nint first, nuint second);

    private sealed class Session(WmmeVoiceAudioEngine owner, VoiceAudioConfiguration settings) : IWaveProvider, IDisposable
    {
        private readonly AudioFrameEncoder _encoder = new(settings.Codec);
        private readonly AudioFrameDecoder _decoder = new(settings.Codec);
        private readonly PacketLossConcealer _concealer = new(settings.Codec);
        private readonly short[] _capture = new short[settings.SamplesPerFrame];
        private readonly Lock _dsp = new();
        private readonly VoiceProcessor _processor = new((int)settings.Codec.SampleRate(), settings.AutomaticGainControl,
            settings.NoiseSuppression, backgroundVoiceSuppression: settings.BackgroundVoiceSuppression);
        private readonly float[] _near = new float[settings.Codec.SampleRate() / 100];
        private readonly float[] _far = new float[settings.Codec.SampleRate() / 100];
        private readonly WaveIn _input = new();
        private readonly WaveOut _output = new();
        private int _nearCount, _captured, _played, _reverseCount;
        private SpeechGainControl? _receiveGain;
        private short[] _playback = [];
        private float[] _receiveSamples = [];
        private float _voicePeak, _soundPeak;
        private volatile bool _closed;

        public WaveFormat WaveFormat { get; } = new((int)settings.Codec.SampleRate(), 16, 1);

        public void Open()
        {
            using var trace = new AudioOperationTrace(owner.Handlers.Diagnostic, "WMME open", "device selection");
            _input.DeviceNumber = Device(settings.InputDeviceId, AudioDeviceDirection.Capture);
            _output.DeviceNumber = Device(settings.OutputDeviceId, AudioDeviceDirection.Render);
            _input.WaveFormat = WaveFormat;
            _input.BufferMilliseconds = _output.BufferMilliseconds = BufferMilliseconds;
            _input.NumberOfBuffers = _output.NumberOfBuffers = BufferCount;
            _input.DataAvailable += Capture;
            _input.RecordingStopped += Stopped;
            _output.PlaybackStopped += Stopped;
            trace.Stage = "waveOutOpen";
            _output.Init(this);
            trace.Stage = "waveOut playback";
            _output.Play();
            trace.Stage = "waveIn open and start";
            _input.StartRecording();
            owner.Handlers.Diagnostic?.Invoke($"WMME: PCM {WaveFormat.SampleRate} Гц, вход {_input.DeviceNumber}, выход {_output.DeviceNumber}");
        }

        private void Stopped(object? sender, StoppedEventArgs args)
        {
            if (_closed || args.Exception is not { } error) { return; }
            var handlers = owner.Handlers;
            _ = Task.Run(() =>
            {
                if (_closed) { return; }
                AudioWorkerBoundary.Run(
                    () => handlers.Event?.Invoke(new VoiceAudioEvent.Broken($"WMME: {error.Message}")),
                    failure => System.Diagnostics.Trace.TraceError($"WMME stopped: {failure}"));
            });
        }

        private void Capture(object? sender, WaveInEventArgs args)
        {
            if (_closed) { return; }
            foreach (short sample in MemoryMarshal.Cast<byte, short>(args.BufferSpan))
            {
                _near[_nearCount++] = sample / 32768f;
                if (_nearCount != _near.Length) { continue; }
                _nearCount = 0;
                lock (_dsp)
                {
                    if (_closed) { return; }
                    _processor.Process(_near, _near, 120);
                }
                float gain = owner._configuration.MicrophoneGain;
                foreach (float processed in _near)
                {
                    float value = processed * gain;
                    _capture[_captured++] = Pcm(value);
                    if (_captured == _capture.Length)
                    {
                        _captured = 0;
                        if (!_closed) { owner.Handlers.EncodedFrame?.Invoke(_encoder.Encode(_capture)); }
                    }
                }
                lock (_dsp)
                {
                    foreach (float value in _near) { _voicePeak = Math.Max(_voicePeak, Math.Abs(value * gain)); }
                }
            }
        }

        public int Read(Span<byte> buffer)
        {
            buffer.Clear();
            if (_closed) { return buffer.Length; }
            var dest = MemoryMarshal.Cast<byte, short>(buffer);
            int position = 0;
            while (position < dest.Length)
            {
                if (_played >= _playback.Length)
                {
                    var next = owner.Handlers.NeedsFrame?.Invoke();
                    if (next is not { } frame) { break; }
                    _playback = frame.IsConcealment ? _concealer.Conceal(settings.SamplesPerFrame) : _decoder.Decode(frame.Payload.Span);
                    if (_playback.Length == 0) { break; }
                    if (!frame.IsConcealment) { _concealer.ReceiveInPlace(_playback); }
                    owner.Handlers.DecodedSamples?.Invoke(_playback);
                    if (owner._configuration.ReceiveGainControl)
                    {
                        _receiveGain ??= new SpeechGainControl(WasapiVoiceAudioEngine.ReceiveTargetDb,
                            WasapiVoiceAudioEngine.ReceiveMaximumBoostDb, WasapiVoiceAudioEngine.ReceiveMaximumCutDb);
                        if (_receiveSamples.Length < _playback.Length) { _receiveSamples = new float[_playback.Length]; }
                        Span<float> floats = _receiveSamples.AsSpan(0, _playback.Length);
                        for (int i = 0; i < floats.Length; i++) { floats[i] = _playback[i] / 32768f; }
                        for (int offset = 0; offset < floats.Length; offset += _far.Length)
                        {
                            _receiveGain.Process(floats.Slice(offset, Math.Min(_far.Length, floats.Length - offset)));
                        }
                        for (int i = 0; i < floats.Length; i++) { _playback[i] = Pcm(floats[i]); }
                    }
                    else { _receiveGain = null; }
                    _played = 0;
                }
                int count = Math.Min(dest.Length - position, _playback.Length - _played);
                for (int i = 0; i < count; i++) { dest[position++] = Pcm(_playback[_played++] / 32768f * owner._configuration.PlaybackVolume); }
            }
            lock (_dsp)
            {
                if (_closed) { return buffer.Length; }
                foreach (short sample in dest)
                {
                    float value = sample / 32768f;
                    _soundPeak = Math.Max(_soundPeak, Math.Abs(value));
                    _far[_reverseCount++] = value;
                    if (_reverseCount == _far.Length) { _processor.AnalyzeReverse(_far); _reverseCount = 0; }
                }
            }
            return buffer.Length;
        }

        private static short Pcm(float value) => (short)Math.Clamp(value * 32768f, short.MinValue, short.MaxValue);

        internal AudioLevels TakeLevels()
        {
            lock (_dsp)
            {
                var levels = new AudioLevels(_voicePeak, _soundPeak);
                _voicePeak = _soundPeak = 0;
                return levels;
            }
        }

        public void Dispose()
        {
            using var trace = new AudioOperationTrace(owner.Handlers.Diagnostic, "WMME close", "waveIn release");
            _closed = true;
            _input.DataAvailable -= Capture;
            try { _input.Dispose(); }
            finally
            {
                trace.Stage = "waveOut release";
                try { _output.Dispose(); }
                finally { lock (_dsp) { _processor.Dispose(); } }
            }
        }
    }
}
