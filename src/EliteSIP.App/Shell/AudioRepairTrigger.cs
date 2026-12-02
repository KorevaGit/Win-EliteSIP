using System.Diagnostics;
using System.IO;

namespace EliteSIP.App.Shell;

/// <summary>
/// Будит задачу <c>EliteSIP\AudioRepair</c>: та от SYSTEM перезапускает
/// зависшую USB-гарнитуру — ровно то, что оператор делал руками.
/// </summary>
///
/// <remarks>
/// Аргументов задаче не передаётся: что перезапускать, она решает сама (см.
/// <c>AudioRepair</c> в обновляльщике). Здесь — только не будить её чаще раза
/// в две минуты: свои пределы у задачи есть, но каждый запуск — это процесс
/// и строка в журнале.
/// </remarks>
internal sealed class AudioRepairTrigger(Action<string> log, Func<DateTimeOffset>? clock = null, Func<bool>? run = null)
{
    internal const string TaskName = @"EliteSIP\AudioRepair";
    internal static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(2);

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private readonly Lock _gate = new();
    private DateTimeOffset? _last;

    /// <returns><c>false</c> — рано: прошлый запуск был недавно.</returns>
    internal bool Request(string reason)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock();
            if (_last is { } last && now - last < MinimumGap)
            {
                return false;
            }

            _last = now;
        }

        log($"ремонт гарнитуры: будим задачу ({reason})");
        _ = Task.Run(() =>
        {
            if (!(run ?? RunTask)())
            {
                log("ремонт гарнитуры: задача не запустилась — нужна установка свежей версии от администратора");
            }
        });
        return true;
    }

    private bool RunTask()
    {
        try
        {
            ProcessStartInfo start = new("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("/Run");
            start.ArgumentList.Add("/TN");
            start.ArgumentList.Add(TaskName);

            using var process = Process.Start(start);
            if (process is null) { return false; }
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            return process.WaitForExit(10_000) && process.ExitCode == 0;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            log($"ремонт гарнитуры: {error.Message}");
            return false;
        }
    }
}
