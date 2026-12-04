using System.ComponentModel;
using System.Diagnostics;

namespace EliteSIP.App.Shell;

/// <summary>Samples Windows audio engine CPU independently of the call and WASAPI threads.</summary>
internal sealed class AudioGraphMonitor : IDisposable
{
    private readonly Action<string> _log;
    private readonly System.Threading.Timer _timer;
    private readonly Dictionary<int, TimeSpan> _previous = [];
    private long _timestamp;
    private bool _hot;
    private string? _availability;
    private int _sampling;
    private int _disposed;

    internal AudioGraphMonitor(Action<string> log)
    {
        _log = log;
        _timer = new System.Threading.Timer(_ => Sample(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private void Sample()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _sampling, 1) != 0) { return; }
        try
        {
            long now = Stopwatch.GetTimestamp();
            double elapsed = Stopwatch.GetElapsedTime(_timestamp, now).TotalSeconds;
            Dictionary<int, TimeSpan> current = [];
            List<string> readings = [];
            int inaccessible = 0;
            double total = 0;
            foreach (var process in Process.GetProcessesByName("audiodg"))
            {
                using (process)
                {
                    try
                    {
                        int pid = process.Id;
                        var cpu = process.TotalProcessorTime;
                        current.Add(pid, cpu);
                        if (_previous.TryGetValue(pid, out var before) && cpu >= before && elapsed > 0)
                        {
                            double percent = 100 * (cpu - before).TotalSeconds / elapsed / Environment.ProcessorCount;
                            total += percent;
                            readings.Add($"PID {pid}={percent:F1}%");
                        }
                    }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        inaccessible++;
                    }
                }
            }

            string availability = $"PID=[{string.Join(",", current.Keys.Order())}], недоступно={inaccessible}";
            if (_availability != availability)
            {
                _availability = availability;
                _log($"audiodg: {availability}");
            }
            if (_hot && !current.Keys.Any(_previous.ContainsKey))
            {
                _hot = false;
                _log("audiodg: прежний процесс исчез или счётчик недоступен");
            }
            if (readings.Count > 0 && (_hot ? total < 35 : total >= 50))
            {
                _hot = !_hot;
                _log($"audiodg: {(_hot ? "высокая нагрузка" : "нагрузка снизилась")}, CPU {total:F1}% за {elapsed:F1} с, {string.Join(", ", readings)}");
            }

            _previous.Clear();
            foreach (var entry in current) { _previous.Add(entry.Key, entry.Value); }
            _timestamp = now;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Trace.TraceWarning($"audiodg: {error.Message}");
        }
        finally { Volatile.Write(ref _sampling, 0); }
    }

    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        _timer.Dispose();
    }
}
