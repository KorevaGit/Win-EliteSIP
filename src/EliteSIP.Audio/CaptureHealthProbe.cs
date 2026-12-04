using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace EliteSIP.Audio;

/// <summary>Что показала проверка микрофона вне звонка.</summary>
public enum CaptureHealth
{
    /// <summary>Кадры идут, в них есть сигнал.</summary>
    Healthy,

    /// <summary>Кадры идут, но в них цифровой ноль: скорее всего, кнопка на гарнитуре.</summary>
    DigitalSilence,

    /// <summary>Поток открылся, но не отдал ни одного кадра: устройство зависло.</summary>
    NoFrames,

    /// <summary>Открытие не вернулось из Windows за отведённое время.</summary>
    Hung,

    /// <summary>Микрофона в системе нет.</summary>
    NoDevice,

    /// <summary>Windows отказала в открытии.</summary>
    Failed,
}

public sealed record CaptureProbeResult(CaptureHealth Health, string? DeviceName, string Detail, string? DeviceId = null)
{
    /// <summary>Гарнитура не отвечает: нужен ремонт, а не подсказка оператору.</summary>
    public bool NeedsRepair => Health is CaptureHealth.NoFrames or CaptureHealth.Hung;
}

/// <summary>
/// Короткая проверка микрофона вне звонка: открыть так же, как откроет
/// звонок, послушать доли секунды и закрыть.
/// </summary>
///
/// <remarks>
/// Нужна, чтобы зависшую гарнитуру находить до клиента, а не на нём: после
/// сна на RDHM90J первый же звонок шёл без единого кадра с микрофона, а
/// 1 декабря на EEJ9SOD открытие звука висело почти шесть минут. Поэтому
/// проверка идёт на своём потоке и ждётся с пределом: зависший вызов Windows
/// остаётся висеть там, а не у вызывающего, и новая проверка, пока он не
/// вернулся, не начинается для того же входа — сразу отвечает «зависло».
/// </remarks>
public static class CaptureHealthProbe
{
    public static readonly TimeSpan ListenWindow = TimeSpan.FromMilliseconds(800);
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(4);

    private const long BufferDuration = 1_000_000;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> InFlight =
        new(StringComparer.OrdinalIgnoreCase);

    public static Task<CaptureProbeResult> RunAsync(string? inputDeviceId, WindowsCaptureProcessing processing) =>
        Run(inputDeviceId, processing, exact: false);

    public static Task<CaptureProbeResult> RunExactAsync(string? inputDeviceId, WindowsCaptureProcessing processing) =>
        Run(inputDeviceId, processing, exact: true);

    private static Task<CaptureProbeResult> Run(string? inputDeviceId, WindowsCaptureProcessing processing, bool exact)
    {
        string key = inputDeviceId ?? string.Empty;
        if (!InFlight.TryAdd(key, 0))
        {
            return Task.FromResult(new CaptureProbeResult(CaptureHealth.Hung, null, "прежняя проверка ещё не вернулась из Windows", inputDeviceId));
        }

        var completion = new TaskCompletionSource<CaptureProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.TrySetResult(Probe(inputDeviceId, processing, exact)); }
            catch (Exception error) when (AudioDeviceCatalog.IsAudioFailure(error) || error is InvalidOperationException or ArgumentException or VoiceAudioException or NAudio.MmException)
            {
                completion.TrySetResult(new CaptureProbeResult(CaptureHealth.Failed, null, error.Message, inputDeviceId));
            }
            finally { InFlight.TryRemove(key, out _); }
        })
        {
            IsBackground = true,
            Name = "elitesip-audio-probe",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return WithDeadlineAsync(completion.Task, inputDeviceId);
    }

    internal static CaptureHealth Classify(long frames, bool signal) =>
        frames == 0 ? CaptureHealth.NoFrames : signal ? CaptureHealth.Healthy : CaptureHealth.DigitalSilence;

    private static async Task<CaptureProbeResult> WithDeadlineAsync(Task<CaptureProbeResult> probe, string? inputDeviceId)
    {
        if (await Task.WhenAny(probe, Task.Delay(Deadline)).ConfigureAwait(false) == probe)
        {
            return await probe.ConfigureAwait(false);
        }

        return new CaptureProbeResult(CaptureHealth.Hung, null, $"открытие микрофона не вернулось за {Deadline.TotalSeconds:0} с", inputDeviceId);
    }

    private static CaptureProbeResult Probe(string? inputDeviceId, WindowsCaptureProcessing processing, bool exact)
    {
        using MMDevice? input = OpenInput(inputDeviceId, exact);
        if (input is null)
        {
            return new CaptureProbeResult(CaptureHealth.NoDevice, null, "микрофона нет");
        }

        if (WmmeVoiceAudioEngine.IsSelected)
        {
            using var wave = new WaveIn
            {
                DeviceNumber = WmmeVoiceAudioEngine.Device(input.ID, AudioDeviceDirection.Capture),
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 20,
            };
            long frames = 0;
            int signal = 0;
            wave.DataAvailable += (_, args) =>
            {
                Interlocked.Add(ref frames, args.BytesRecorded / 2);
                if (args.BufferSpan.ContainsAnyExcept((byte)0)) { Volatile.Write(ref signal, 1); }
            };
            wave.StartRecording();
            Thread.Sleep(ListenWindow);
            wave.StopRecording();
            long count = Interlocked.Read(ref frames);
            return new CaptureProbeResult(Classify(count, Volatile.Read(ref signal) != 0),
                input.FriendlyName, $"WMME: {count} кадров", input.ID);
        }

        var (result, raw) = Listen(input, processing);
        if (result.Health != CaptureHealth.NoFrames || !raw)
        {
            return result;
        }

        // Молчит в RAW — пробуем обычный путь. Ожил: значит, завис только RAW,
        // и звонки этого устройства тоже пойдут обычным путём.
        WasapiVoiceAudioEngine.RawUnsafeInputs.TryAdd(input.ID, 0);
        var (retry, _) = Listen(input, processing);
        return retry with { Detail = $"в RAW ни одного кадра; {retry.Detail}" };
    }

    private static (CaptureProbeResult Result, bool Raw) Listen(MMDevice input, WindowsCaptureProcessing processing)
    {
        string name = input.FriendlyName;
        string id = input.ID;
        using AudioClient client = input.CreateAudioClient();
        (string mode, bool raw) = ApplyMode(client, input, processing);
        WaveFormat format = client.MixFormat;
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, BufferDuration, 0, format, Guid.Empty);
        AudioCaptureClient capture = client.AudioCaptureClient;

        long frames = 0;
        bool signal = false;
        byte[] scratch = [];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        client.Start();
        try
        {
            while (clock.Elapsed < ListenWindow)
            {
                Thread.Sleep(20);
                while (capture.GetNextPacketSize() > 0)
                {
                    nint buffer = capture.GetBuffer(out int count, out AudioClientBufferFlags flags);
                    frames += count;
                    if (!signal && count > 0 && (flags & AudioClientBufferFlags.Silent) == 0)
                    {
                        int bytes = count * format.BlockAlign;
                        if (scratch.Length < bytes) { scratch = new byte[bytes]; }
                        Marshal.Copy(buffer, scratch, 0, bytes);
                        signal = scratch.AsSpan(0, bytes).ContainsAnyExcept((byte)0);
                    }

                    capture.ReleaseBuffer(count);
                }
            }
        }
        finally
        {
            client.Stop();
        }

        CaptureHealth health = Classify(frames, signal);
        return (new CaptureProbeResult(health, name, $"{frames} кадров за {clock.Elapsed.TotalMilliseconds:0} мс, {mode}", id), raw);
    }

    private static MMDevice? OpenInput(string? id, bool exact)
    {
        if (!string.IsNullOrEmpty(id))
        {
            var saved = AudioDeviceCatalog.Open(id);
            if (saved is not null || exact) { return saved; }
        }

        return AudioDeviceCatalog.Default(AudioDeviceDirection.Capture) is AudioDevice fallback
            ? AudioDeviceCatalog.Open(fallback.Id)
            : null;
    }

    /// <summary>Режим — тот же, что выберет звонок: иначе проверка смотрела бы не на тот путь в драйвере.</summary>
    private static (string Mode, bool Raw) ApplyMode(AudioClient client, MMDevice input, WindowsCaptureProcessing processing)
    {
        AudioTransport transport = AudioDeviceCatalog.TransportOf(input);
        using MMDevice? output = AudioDeviceCatalog.Default(AudioDeviceDirection.Render) is AudioDevice render
            ? AudioDeviceCatalog.Open(render.Id)
            : null;
        bool headset = output is not null && AudioDeviceCatalog.IsHeadsetPair(
            transport, input.FriendlyName, AudioDeviceCatalog.TransportOf(output), output.FriendlyName);
        bool echoFree = output is null || AudioDeviceCatalog.IsEchoFree(output);
        bool raw = WindowsCaptureProcessingPolicy.WantsRaw(processing, transport, headset, echoFree)
            && AudioDeviceCatalog.SupportsRaw(input)
            && !WasapiVoiceAudioEngine.RawUnsafeInputs.ContainsKey(input.ID);

        if (raw)
        {
            try
            {
                client.SetClientProperties(AudioStreamCategory.Communications, AudioClientStreamOptions.Raw);
                return ("RAW", true);
            }
            catch (COMException)
            {
            }
        }

        client.SetClientProperties(AudioStreamCategory.Communications, AudioClientStreamOptions.None);
        return ("с обработкой Windows", false);
    }
}
