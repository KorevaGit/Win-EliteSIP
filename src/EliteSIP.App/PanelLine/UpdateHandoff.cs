using System.Diagnostics;
using System.IO;

namespace EliteSIP.App.PanelLine;

/// <summary>
/// Передача обновления обновляльщику.
/// </summary>
///
/// <remarks>
/// <b>Почему приложение больше не ставит обновление само.</b> Машины заказчика
/// заперты политикой ограниченного использования программ: разрешён запуск
/// только из <c>Program Files</c>, <c>Program Files (x86)</c> и
/// <c>Windows</c>, а прав администратора у оператора нет. Скачанный установщик
/// лежит там, откуда запуск запрещён, и ставить его надо туда, куда оператор
/// писать не может, — то есть сделать это отсюда нельзя ни при каком раскладе.
///
/// Ставит <c>EliteSIP.Updater</c>: он лежит рядом с программой в
/// <c>Program Files</c> и запускается задачей планировщика от SYSTEM. Отсюда
/// уходят ровно две вещи — отметка о согласии оператора и попытка разбудить
/// задачу, чтобы не ждать её десятиминутного такта.
///
/// Решение отменяет запись W12 об установке в профиль пользователя: под этой
/// политикой программа из профиля не запустилась бы вовсе.
/// </remarks>
internal static class UpdateHandoff
{
    /// <summary>Имя задачи. То же, что заводит установщик.</summary>
    private const string TaskName = @"EliteSIP\Update";

    /// <summary>Общий каталог: сюда качает приложение, отсюда читает SYSTEM.</summary>
    internal static string SharedDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EliteSIP");

    internal static string UpdatesDirectory { get; } = Path.Combine(SharedDirectory, "updates");

    private static string RequestPath => Path.Combine(SharedDirectory, "update-requested");

    private static string StartedPath => Path.Combine(SharedDirectory, "started");

    /// <summary>
    /// Отмечает, что этот выпуск запустился и прожил минуту.
    /// </summary>
    ///
    /// <remarks>
    /// По этой отметке обновляльщик отличает выпуск, который не запускается
    /// вовсе. Такой выпуск согласия на исправление дать не может, и обновляльщик
    /// ставит исправление без него (<c>Recovery</c> в обновляльщике). Отметка
    /// одна на машину: её смысл — «этот выпуск жив», а не «жив у этого
    /// оператора».
    /// </remarks>
    internal static void MarkStarted(Version version, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(SharedDirectory);
            File.WriteAllText(StartedPath, version.ToString(3));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Не беда для работы, но обновляльщик сочтёт выпуск не запускавшимся
            // и, пока софтфон закрыт, поставит следующий без вопроса.
            log($"отметка о запуске не записана: {error.Message}");
        }
    }

    /// <summary>
    /// Оставляет отметку «оператор согласился на эту версию».
    /// </summary>
    ///
    /// <remarks>
    /// Версией, а не пустым файлом: обновляльщик ставит ровно то, на что
    /// согласились. Если на канале за это время появился выпуск новее, он
    /// откажется и будет ждать нового согласия: спрашивать человека — не его
    /// дело, а наше.
    /// </remarks>
    internal static string? Request(Version version, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(SharedDirectory);
            string request = $"{version.ToString(3)} ready {Guid.NewGuid():N}";
            File.WriteAllText(RequestPath, request);
            return request;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Каталога нет или он закрыт — значит программа поставлена не нашим
            // установщиком. Обновиться она не сможет, и сказать об этом надо.
            log($"обновление не передано: {error.Message}");

            return null;
        }
    }

    internal static bool IsInstallerReady(string request)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "updates", "install-ready");
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromSeconds(45)
                && string.Equals(File.ReadAllText(path), request, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Будит задачу, чтобы не ждать её такта.
    /// </summary>
    ///
    /// <remarks>
    /// Не беда, если не вышло: задача просыпается сама каждые десять минут и
    /// увидит отметку тогда. Готовность установки подтверждается отдельно.
    ///
    /// Аргументов задаче не передаётся, и это намеренно: задача работает от
    /// SYSTEM, а аргументы от вызывающего означали бы запуск произвольного кода
    /// с её правами.
    /// </remarks>
    internal static bool Trigger(Action<string> log)
    {
        try
        {
            ProcessStartInfo start = new("schtasks.exe")
            {
                Arguments = $"/Run /TN \"{TaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(start);
            if (process is null)
            {
                return false;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                ReportTriggerFailure("истекло время ожидания schtasks", log);
                return false;
            }

            if (process.ExitCode != 0)
            {
                var detail = string.Join(" ", new[] { errors, output }
                    .Where(task => task.IsCompletedSuccessfully)
                    .Select(task => task.Result.Trim())
                    .Where(value => value.Length > 0));
                ReportTriggerFailure($"код {process.ExitCode}; {detail}", log);
                return false;
            }

            log("запуск задачи обновления подтверждён планировщиком");
            return true;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            ReportTriggerFailure(error.Message, log);

            return false;
        }
    }

    private static void ReportTriggerFailure(string detail, Action<string> log)
    {
        detail = detail.ReplaceLineEndings(" ").Trim();
        if (detail.Length > 400) { detail = detail[..400]; }
        var message = $"задача обновления не запустилась: {detail}";
        log($"{message} — подождём её такта");
        ClientEventLog.Shared.NoteError(message);
    }
}
