using EliteSIP.Audio;

namespace EliteSIP.App.Shell;

/// <summary>
/// Проверяет микрофон вне звонков: при запуске, после сна, при смене
/// устройств и раз в десять минут простоя.
/// </summary>
///
/// <remarks>
/// Зависшая гарнитура до сих пор находилась только на клиенте: оператор
/// принимал звонок и говорил в пустоту (RDHM90J, 1 и 2 декабря 2026). Здесь
/// её находят заранее, и панель говорит об этом до звонка. Пока гарнитура
/// не отвечает, проверка повторяется чаще — чтобы предупреждение ушло,
/// как только её переподключили. Такт — с потока окна, из такта статусов
/// <see cref="PhoneService"/>.
/// </remarks>
internal sealed class AudioHealthWatch : IDisposable
{
    internal static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan IdleInterval = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan TroubleInterval = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    private readonly Func<bool> _isBusy;
    private readonly Func<(string? InputDeviceId, WindowsCaptureProcessing Processing)> _configuration;
    private readonly Func<string?, WindowsCaptureProcessing, Task<CaptureProbeResult>> _probe;
    private readonly Action<CaptureProbeResult> _onResult;
    private readonly Func<CaptureProbeResult, Task<CaptureProbeResult?>>? _probeFallback;
    private readonly Action<string> _log;
    private readonly AudioDeviceWatch? _devices;
    private DateTimeOffset _next;
    private string _reason = "запуск";
    private bool _checking;
    private bool _disposed;
    internal event Action<AudioDeviceChange>? DeviceChanged;

    internal AudioHealthWatch(
        Func<bool> isBusy,
        Func<(string? InputDeviceId, WindowsCaptureProcessing Processing)> configuration,
        Action<CaptureProbeResult> onResult,
        Action<string> log,
        Action<Action> post,
        Func<string?, WindowsCaptureProcessing, Task<CaptureProbeResult>>? probe = null,
        DateTimeOffset? now = null,
        Func<CaptureProbeResult, Task<CaptureProbeResult?>>? probeFallback = null)
    {
        _isBusy = isBusy;
        _configuration = configuration;
        _onResult = onResult;
        _log = log;
        _probe = probe ?? CaptureHealthProbe.RunAsync;
        _probeFallback = probeFallback;
        _next = (now ?? DateTimeOffset.Now) + StartupDelay;

        if (probe is not null) { return; }
        try
        {
            _devices = new AudioDeviceWatch(change =>
            {
                DeviceChanged?.Invoke(change);
                if (change.Direction is null or AudioDeviceDirection.Capture)
                {
                    post(() => RequestSoon("сменились устройства"));
                }
            });
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or PlatformNotSupportedException)
        {
            _log($"проверка звука: за устройствами не следим ({error.Message})");
        }
    }

    internal DateTimeOffset NextCheck => _next;

    internal CaptureProbeResult? Last { get; private set; }

    /// <summary>Проверить вскоре: после сна, смены устройств, конца звонка.</summary>
    internal void RequestSoon(string reason, DateTimeOffset? now = null)
    {
        DateTimeOffset soon = (now ?? DateTimeOffset.Now) + Settle;
        if (soon < _next)
        {
            _next = soon;
            _reason = reason;
        }
    }

    internal async Task TickAsync(DateTimeOffset? now = null)
    {
        DateTimeOffset moment = now ?? DateTimeOffset.Now;
        if (_disposed || _checking || moment < _next || _isBusy())
        {
            return;
        }

        _checking = true;
        string reason = _reason;
        try
        {
            var (input, processing) = _configuration();
            CaptureProbeResult result = await _probe(input, processing).ConfigureAwait(true);
            if (_disposed) { return; }

            Last = result;
            _reason = "простой";
            _next = (now ?? DateTimeOffset.Now) + (result.NeedsRepair ? TroubleInterval : IdleInterval);

            _log($"проверка звука ({reason}): {Describe(result.Health)}; «{result.DeviceName ?? "—"}»; {result.Detail}");
            _onResult(result);
            if (_probeFallback is not null && !_disposed && !_isBusy())
            {
                var fallback = await _probeFallback(result).ConfigureAwait(true);
                if (!_disposed && fallback is not null)
                {
                    _log($"проверка запасного микрофона ({reason}): {Describe(fallback.Health)}; «{fallback.DeviceName ?? "—"}»; {fallback.Detail}");
                }
            }
        }
        finally
        {
            _checking = false;
        }
    }

    internal static string Describe(CaptureHealth health) => health switch
    {
        CaptureHealth.Healthy => "микрофон отвечает",
        CaptureHealth.DigitalSilence => "микрофон отдаёт тишину (кнопка на гарнитуре?)",
        CaptureHealth.NoFrames => "микрофон не отдаёт кадров — гарнитура зависла",
        CaptureHealth.Hung => "Windows не вернула микрофон — гарнитура зависла",
        CaptureHealth.NoDevice => "микрофона нет",
        _ => "микрофон не открылся",
    };

    public void Dispose()
    {
        _disposed = true;
        _devices?.Dispose();
    }
}
