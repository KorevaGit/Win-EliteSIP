using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using EliteSIP.PanelLink;

namespace EliteSIP.Updater;

/// <summary>
/// Перезапуск зависшей USB-гарнитуры от SYSTEM — то, что оператор делал
/// руками, выключая и включая устройство.
/// </summary>
///
/// <remarks>
/// Зовётся задачей <c>EliteSIP\AudioRepair</c>, которую будит приложение,
/// когда гарнитура не отдаёт звук. У задачи одно фиксированное действие и нет
/// аргументов от вызывающего: что перезапускать, решается здесь, и только
/// среди подключённых USB-устройств со звуковым интерфейсом. Частота
/// ограничена — не чаще раза в две минуты и не больше пяти раз в час, — а
/// учёт лежит в каталоге, куда оператор не пишет.
/// </remarks>
internal static class AudioRepair
{
    internal static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(2);
    internal const int HourlyLimit = 5;
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromSeconds(30);

    internal static string History { get; } = Path.Combine(Paths.TrustedUpdates, "audio-repairs");

    internal static int Run(UpdaterLog log)
    {
        DateTime now = DateTime.UtcNow;
        List<DateTime> history = ReadHistory();
        if (!IsAllowed(history, now, out string why))
        {
            log.Write($"ремонт звука пропущен: {why}");
            WriteReport(log, new(now, $"пропущен: {why}", []));
            return 0;
        }

        List<string> targets = [.. Parents(UsbAudioPower.ReadInstances()).Where(IsPresent)];
        if (targets.Count == 0)
        {
            log.Write("ремонт звука: подключённых USB-гарнитур нет");
            WriteReport(log, new(now, "подключённых USB-гарнитур нет", []));
            return 0;
        }

        history.Add(now);
        WriteHistory(history.Where(moment => now - moment < TimeSpan.FromHours(1)));

        var outcomes = new List<string>(targets.Count);
        foreach (string target in targets)
        {
            string outcome = $"{target} — {Restart(target)}";
            outcomes.Add(outcome);
            log.Write($"ремонт звука: {outcome}");
        }

        WriteReport(log, new(now, "завершён", [.. outcomes]));
        return 0;
    }

    private static void WriteReport(UpdaterLog log, AudioRepairReport report)
    {
        string path = Path.Combine(Paths.TrustedUpdates, AudioRepairReport.FileName);
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(report));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.Write($"ремонт звука: результат не записан ({error.Message})");
        }
    }

    internal static bool IsAllowed(IReadOnlyCollection<DateTime> history, DateTime now, out string why)
    {
        if (history.Any(moment => now - moment < MinimumGap && moment <= now))
        {
            why = $"прошлый был меньше {MinimumGap.TotalMinutes:0} минут назад";
            return false;
        }

        if (history.Count(moment => now - moment < TimeSpan.FromHours(1) && moment <= now) >= HourlyLimit)
        {
            why = $"за час уже {HourlyLimit}";
            return false;
        }

        why = string.Empty;
        return true;
    }

    /// <summary>
    /// Что перезапускать: составного родителя гарнитуры, если он есть, —
    /// интерфейсы перезапустятся вместе с ним, — иначе само звуковое устройство.
    /// </summary>
    internal static IReadOnlyList<string> Parents(IEnumerable<UsbAudioPower.UsbInstance> instances)
    {
        var targets = UsbAudioPower.AudioTargets(instances);
        var parents = targets.Where(item => !item.Device.Contains("&MI_", StringComparison.OrdinalIgnoreCase)).ToList();
        var chosen = parents.Count > 0
            ? parents
            : targets.Where(item => item.CompatibleIds.Any(id => id.StartsWith(@"USB\Class_01", StringComparison.OrdinalIgnoreCase))).ToList();
        return [.. chosen.Select(item => $@"USB\{item.Device}\{item.Instance}").Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static bool IsPresent(string instanceId) => CM_Locate_DevNodeW(out _, instanceId, 0) == 0;

    private static string Restart(string instanceId)
    {
        try
        {
            ProcessStartInfo start = new(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("/restart-device");
            start.ArgumentList.Add(instanceId);

            using Process? process = Process.Start(start);
            if (process is null) { return "pnputil не запустился"; }
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(RestartTimeout))
            {
                return $"pnputil не вернулся за {RestartTimeout.TotalSeconds:0} с";
            }

            return process.ExitCode == 0 ? "перезапущено" : $"pnputil код {process.ExitCode}";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            return $"не перезапущено: {error.Message}";
        }
    }

    private static List<DateTime> ReadHistory()
    {
        try
        {
            if (!File.Exists(History)) { return []; }
            return [.. File.ReadAllLines(History)
                .Select(line => DateTime.TryParse(line, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var moment) ? moment : (DateTime?)null)
                .OfType<DateTime>()];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void WriteHistory(IEnumerable<DateTime> history)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(History)!);
            File.WriteAllLines(History, history.Select(moment => moment.ToString("O", CultureInfo.InvariantCulture)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
}
