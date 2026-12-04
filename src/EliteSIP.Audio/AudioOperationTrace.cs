using System.Diagnostics;

namespace EliteSIP.Audio;

/// <summary>Reports a blocked control operation without taking the audio engine lock.</summary>
internal sealed class AudioOperationTrace : IDisposable
{
    private readonly Action<string>? _log;
    private readonly string _operation;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Timer? _timer;
    private string _stage;
    private int _finished;

    internal AudioOperationTrace(Action<string>? log, string operation, string stage)
    {
        _log = log;
        _operation = $"{operation} #{Interlocked.Increment(ref _sequence)} thread={Environment.CurrentManagedThreadId}";
        _stage = stage;
        if (log is not null)
        {
            _timer = new Timer(_ => Report(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60));
        }
    }

    private static long _sequence;

    internal string Stage { set => Volatile.Write(ref _stage, value); }

    private void Report()
    {
        if (Volatile.Read(ref _finished) == 0) { Write("ожидание"); }
    }

    private void Write(string status) => AudioWorkerBoundary.Run(
        () => _log?.Invoke($"WASAPI {_operation}: {status}, этап={Volatile.Read(ref _stage)}, всего={Stopwatch.GetElapsedTime(_started).TotalMilliseconds:F0} мс"),
        error => Trace.TraceError($"Audio trace: {error.Message}"));

    public void Dispose()
    {
        Interlocked.Exchange(ref _finished, 1);
        _timer?.Dispose();
        if (Stopwatch.GetElapsedTime(_started) >= TimeSpan.FromSeconds(2)) { Write("выход из операции"); }
    }
}
