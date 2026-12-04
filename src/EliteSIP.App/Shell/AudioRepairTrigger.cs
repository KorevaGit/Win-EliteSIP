using System.Diagnostics;
using System.IO;
using System.Text.Json;
using EliteSIP.PanelLink;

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
internal sealed class AudioRepairTrigger(Action<string> log, Func<DateTimeOffset>? clock = null, Func<bool>? run = null,
    Action<string>? report = null)
{
    internal const string TaskName = @"EliteSIP\AudioRepair";
    internal static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(2);

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private readonly Lock _gate = new();
    private DateTimeOffset? _last;
    private int _running;

    internal bool IsRunning => Volatile.Read(ref _running) > 0;

    /// <returns><c>false</c> — рано: прошлый запуск был недавно.</returns>
    internal bool Request(string reason)
    {
        DateTimeOffset requestedAt = _clock();
        lock (_gate)
        {
            if ((report is not null && IsRunning) || (_last is { } last && requestedAt - last < MinimumGap))
            {
                return false;
            }

            _last = requestedAt;
            Interlocked.Increment(ref _running);
        }

        log($"ремонт гарнитуры: будим задачу ({reason})");
        _ = Task.Run(async () =>
        {
            string? outcome = null;
            try
            {
                if (!(run ?? RunTask)())
                {
                    outcome = "задача не запустилась — нужна установка свежей версии от администратора";
                    log($"ремонт гарнитуры: {outcome}");
                }
                else if (report is not null)
                {
                    log("ремонт гарнитуры: планировщик принял запуск, ждём результат устройства");
                    outcome = await WaitForReportAsync(requestedAt).ConfigureAwait(false);
                    log($"ремонт гарнитуры: результат задачи: {outcome}");
                }
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
            if (outcome is not null) { report?.Invoke(outcome); }
        });
        return true;
    }

    private static async Task<string> WaitForReportAsync(DateTimeOffset requestedAt)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "updates", AudioRepairReport.FileName);
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromMinutes(5))
        {
            try
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var result = JsonSerializer.Deserialize<AudioRepairReport>(input);
                if (result is not null && result.Started >= requestedAt)
                {
                    return string.Join("; ", new[] { result.Status }.Concat(result.Devices));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // Задача ещё пишет результат либо обновляльщик прежней версии.
            }
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }

        return "задача не вернула результат за 5 минут";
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
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                log("ремонт гарнитуры: schtasks не ответил за 10 секунд");
                return false;
            }

            if (process.ExitCode == 0) { return true; }
            string details = string.Join(" ", new[] { errors, output }
                .Where(task => task.IsCompletedSuccessfully)
                .Select(task => task.Result.Trim())
                .Where(detail => detail.Length > 0));
            log($"ремонт гарнитуры: schtasks завершился с кодом {process.ExitCode}: {details}");
            return false;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            log($"ремонт гарнитуры: {error.Message}");
            return false;
        }
    }
}
