using System.ComponentModel;
using System.Diagnostics;
using EliteSIP.App.PanelLine;

namespace EliteSIP.App.Shell;

internal sealed class CallGuardProcessMonitor : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ClickScanGap = TimeSpan.FromSeconds(30);
    private static readonly HashSet<string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AutoClicker", "OPAutoClicker", "GS Auto Clicker", "FastClicker",
    };

    private readonly Func<bool> _enabled;
    private readonly Action<string> _log;
    private readonly Timer _timer;
    private readonly int _sessionId;
    private HashSet<string> _observed = new(StringComparer.OrdinalIgnoreCase);
    private long _lastScan;
    private int _scanning;
    private int _disposed;

    internal CallGuardProcessMonitor(Func<bool> enabled, Action<string> log)
    {
        _enabled = enabled;
        _log = log;
        using var current = Process.GetCurrentProcess();
        _sessionId = current.SessionId;
        _timer = new Timer(_ => Scan(nearClick: false), null, TimeSpan.FromSeconds(5), Interval);
    }

    internal void OnSyntheticAttempt()
    {
        if (!_enabled() || Volatile.Read(ref _disposed) != 0) { return; }
        ClientEventLog.Shared.Record(ClientEventLog.Kind.CallGuard, ClientEventLog.Level.Warning,
            "Защищённый вызов: заблокирован программный клик");
        if (CanScan(nearClick: true)) { ThreadPool.QueueUserWorkItem(_ => Scan(nearClick: true)); }
    }

    internal static bool MatchesName(string name) => KnownNames.Contains(name);

    private bool CanScan(bool nearClick)
    {
        long last = Volatile.Read(ref _lastScan);
        return last == 0 || Stopwatch.GetElapsedTime(last) >= (nearClick ? ClickScanGap : Interval);
    }

    private void Scan(bool nearClick)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _scanning, 1) != 0) { return; }
        try
        {
            if (!_enabled())
            {
                _observed.Clear();
                Volatile.Write(ref _lastScan, 0);
                return;
            }
            if (!CanScan(nearClick)) { return; }
            Volatile.Write(ref _lastScan, Stopwatch.GetTimestamp());

            var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == _sessionId && MatchesName(process.ProcessName))
                        {
                            matches.Add(process.ProcessName);
                        }
                    }
                    catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        // Процесс успел завершиться или сведения о сеансе закрыты.
                    }
                }
            }

            if (!_enabled() || Volatile.Read(ref _disposed) != 0) { return; }
            foreach (string match in matches)
            {
                if (!nearClick && _observed.Contains(match)) { continue; }
                ClientEventLog.Shared.Record(ClientEventLog.Kind.CallGuard, ClientEventLog.Level.Info,
                    nearClick
                        ? $"После блокировки программного клика найден процесс «{match}» (совпадение по имени)"
                        : $"Найден возможный автокликер «{match}» (совпадение по имени)");
            }
            _observed = matches;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            _log($"Антикликер: проверка процессов недоступна ({error.GetType().Name})");
        }
        finally { Volatile.Write(ref _scanning, 0); }
    }

    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        _timer.Dispose();
    }
}
