using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Threading;
using EliteSIP.App.Settings;
using EliteSIP.PanelLink;

namespace EliteSIP.App.PanelLine;

/// <summary>
/// Автообновление рабочего места.
/// </summary>
///
/// <remarks>
/// <b>Что здесь происходит по порядку.</b>
///
/// <list type="number">
///   <item><description>Раз в четыре часа с разбросом приложение спрашивает канал
///   и, если там новее, молча качает установщик в фоне. Оператор об этом не
///   знает и знать не должен: качать — нечего решать.</description></item>
///   <item><description>Скачанное сверяется с отпечатком из подписанного
///   манифеста. До оператора доходит только то, что проверку
///   прошло.</description></item>
///   <item><description>И только теперь появляется предложение: две кнопки,
///   «Обновить» и «Отложить». Нажатие «Обновить» ничего не начинает, а
///   завершает — файл уже лежит проверенный, поэтому и выглядит
///   мгновенным.</description></item>
/// </list>
///
/// <b>Кнопки «Пропустить эту версию» нет.</b> Это решение оригинала, и оно
/// перенесено как есть: пропускать версию нельзя вовсе. После отказа новое
/// автоматическое предложение откладывается на четыре часа.
///
/// Отсрочка предложения и расписание проверок действуют независимо.
///
/// <b>Предложение не показывается в разговоре.</b> Проверка та же, что
/// откладывает предустановку.
///
/// <b>Будильник здесь один на две линии.</b> Канал один, и два независимых
/// срока на нём разошлись бы через полгода, когда один поменяли, а про другой
/// забыли. Поэтому такт предустановок переехал сюда же — как и было в оригинале,
/// где расписанием Sparkle не пользовались по той же причине.
///
/// <b>Чем это отличается от оригинала.</b> Sparkle заменён своей линией: тот же
/// подписанный конверт Ed25519, что у предустановок, и обычный установщик Inno
/// Setup вместо архива с приложением. Проверок стало не меньше, а по-другому:
/// подпись манифеста наша, подпись самого установщика — Authenticode, и её
/// проверяет Windows при запуске файла.
/// </remarks>
internal sealed class UpdateService : IDisposable
{
    /// <summary>
    /// Как часто спрашивать канал.
    /// </summary>
    ///
    /// <remarks>
    /// Четыре часа с разбросом — это и есть верхняя граница ожидания. Приложение
    /// обязано ещё и спросить канал при запуске: на машине, которую выключают на
    /// ночь, именно запуск, а не такт, доставляет вчерашний выпуск и вчерашнюю
    /// правку макроса.
    /// </remarks>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(4);

    /// <summary>
    /// Разброс вокруг такта.
    /// </summary>
    ///
    /// <remarks>
    /// Контора сидит за одним адресом, и после сбоя питания тридцать машин
    /// просыпаются в одну секунду. Всплеск дешевле размазать здесь, чем пережить
    /// лимитом на стороне канала.
    /// </remarks>
    private static readonly TimeSpan CheckJitter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Первая проверка после запуска — не мгновенно.
    /// </summary>
    ///
    /// <remarks>
    /// На старте приложение поднимает регистрацию, звук и окна, и отправлять его
    /// при этом ещё и в сеть значит соревноваться с самим собой за первые
    /// секунды, которые человек видит.
    /// </remarks>
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(5);

    /// <summary>Через сколько напомнить о скачанном после «Отложить».</summary>
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromHours(1);

    private readonly Func<bool> _isBusy;
    private readonly Action<string?> _announce;
    private readonly Action _alsoCheckPresets;
    private readonly Action<string> _log;
    private readonly MaintenanceSettings _schedule;

    private readonly DispatcherTimer _handoff = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _cycle = new();
    private readonly DispatcherTimer _reminder = new() { Interval = ReminderInterval };

    private bool _isChecking;

    /// <summary>Скачанный и проверенный установщик. Пока он есть, есть и предложение.</summary>
    private string? _readyInstaller;

    /// <param name="isBusy">идёт ли разговор.</param>
    /// <param name="announce">
    /// сообщить приложению, что версия скачана и ждёт, — или что уже не ждёт.
    /// Замыкание, а не ссылка на окно: службе о нём знать нечего.
    /// </param>
    /// <param name="alsoCheckPresets">спросить канал ещё и о предустановках, тем же тактом.</param>
    internal UpdateService(
        Func<bool> isBusy,
        Action<string?> announce,
        Action alsoCheckPresets,
        Action<string> log,
        MaintenanceSettings? schedule = null)
    {
        _isBusy = isBusy;
        _announce = announce;
        _alsoCheckPresets = alsoCheckPresets;
        _log = log;
        _schedule = schedule ?? new MaintenanceSettings();

        _cycle.Tick += async (_, _) => await TickAsync().ConfigureAwait(true);
        _reminder.Tick += (_, _) => Offer();
        _handoff.Tick += (_, _) => CheckInstallerReady();
    }

    /// <summary>Версия, которая скачана и ждёт решения. <c>null</c> — не ждёт ничего.</summary>
    internal Version? ReadyVersion { get; private set; }

    /// <summary>Идёт ли проверка прямо сейчас — для кнопки «Проверить сейчас».</summary>
    internal bool IsChecking => _isChecking;

    /// <summary>Чем кончилась последняя проверка — или что с ней сейчас.</summary>
    ///
    /// <remarks>
    /// Меняется и по ходу проверки, а не только в конце: «скачиваем, 23 из 54
    /// МБ». Прежде кнопка показывала «Проверяем…» до самого конца — а конец
    /// включал закачку полусотни мегабайт и вопрос об установке, — и на
    /// медленном канале это выглядело вечной проверкой.
    /// </remarks>
    internal string? LastResult
    {
        get => _lastResult;
        private set
        {
            _lastResult = value;
            StatusChanged?.Invoke();
        }
    }

    private string? _lastResult;

    /// <summary>Сменилось <see cref="LastResult"/> или <see cref="IsChecking"/>. В потоке интерфейса.</summary>
    internal event Action? StatusChanged;

    /// <summary>Идущая проверка — чтобы нажатие кнопки к ней присоединилось.</summary>
    private Task? _running;

    /// <summary>Сколько закачка может стоять без единого байта, прежде чем её оборвут.</summary>
    ///
    /// <remarks>
    /// Минута, а не общий срок в четверть часа: оборвавшаяся связь иначе
    /// показывала бы «скачиваем, 12 из 54 МБ» пятнадцать минут подряд.
    /// Медленный канал сюда не попадает — медленный байты всё-таки отдаёт.
    /// </remarks>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(1);

    internal Action<Version?>? ShowOffer { get; set; }

    /// <summary>Что делать перед установкой: снять регистрацию и закрыть приложение.</summary>
    internal Action? PrepareForRestart { get; set; }

    internal Version Installed { get; } =
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Заводит общий будильник и делает первую проверку.</summary>
    internal void Start(bool installStaged)
    {
        // Прибраться — до всего прочего и независимо от того, жива ли линия.
        // Выпуск, который уже встал, не нужен больше никому, а весит он под
        // шестьдесят мегабайт: за десяток обновлений это полгигабайта в каталоге
        // обмена, и растёт оно без предела.
        PruneStaged(version => version > Installed);

        if (Provisioning.Current?.Updates is null)
        {
            // Отладочная сборка на машине без заводской настройки должна
            // работать, просто без обновлений.
            _log("обновления выключены: в заводской настройке нет канала");
            return;
        }

        var remaining = _schedule.NextUpdateCheckAt - DateTimeOffset.UtcNow;
        _cycle.Interval = remaining is { } delay && delay > FirstCheckDelay && delay <= CheckInterval + CheckJitter
            ? delay
            : FirstCheckDelay;
        _cycle.Start();
        if (installStaged) { _ = InstallStagedAtStartupAsync(); }
    }

    /// <summary>Спросить канал прямо сейчас — кнопка в «Диагностике».</summary>
    internal async Task CheckNowAsync()
    {
        // Проверка уже идёт (такт или прошлое нажатие) — ждём её, а не
        // уходим молча: иначе нажатие посреди фоновой закачки не показывало
        // ничего, и кнопка выглядела мёртвой.
        if (_running is { IsCompleted: false } running)
        {
            await running.ConfigureAwait(true);
            return;
        }

        await CheckAsync(userInitiated: true).ConfigureAwait(true);
    }

    private static readonly TimeSpan QuietAfterCall = TimeSpan.FromSeconds(15);
    private long? _callEndedAt;

    internal void OfferAfterCall()
    {
        _callEndedAt = Stopwatch.GetTimestamp();
        if (ReadyVersion is not null) { ScheduleOffer(QuietAfterCall); }
    }

    internal void Offer()
    {
        _reminder.Stop();
        if (ReadyVersion is not { } version || _readyInstaller is null || _isInstalling)
        {
            ShowOffer?.Invoke(null);
            return;
        }
        if (_isBusy())
        {
            HideOfferForCall();
            return;
        }
        if (_schedule.UpdateDeferredUntil is { } deferred
            && deferred - DateTimeOffset.UtcNow is var remaining && remaining > TimeSpan.Zero
            && remaining <= ReminderInterval)
        {
            ShowOffer?.Invoke(null);
            ScheduleOffer(remaining);
            return;
        }
        if (_callEndedAt is { } ended && QuietAfterCall - Stopwatch.GetElapsedTime(ended) is var quiet
            && quiet > TimeSpan.Zero)
        {
            ScheduleOffer(quiet);
            return;
        }
        ShowOffer?.Invoke(version);
    }

    internal void HideOfferForCall()
    {
        ShowOffer?.Invoke(null);
        if (ReadyVersion is not null && !_isInstalling) { ScheduleOffer(TimeSpan.FromSeconds(5)); }
    }

    internal void DismissOffer()
    {
        _schedule.UpdateDeferredUntil = DateTimeOffset.UtcNow + ReminderInterval;
        ShowOffer?.Invoke(null);
        ScheduleOffer(ReminderInterval);
    }

    internal void InstallNow()
    {
        if (_disposed || _isInstalling || _isBusy() || ReadyVersion is null || _readyInstaller is null) { return; }
        _isInstalling = true;
        _cycle.Stop();
        _reminder.Stop();
        ShowOffer?.Invoke(null);
        if (!Install())
        {
            _isInstalling = false;
            _cycle.Start();
            DismissOffer();
        }
    }

    private static string CacheManifestPath => Path.Combine(UpdateHandoff.UpdatesDirectory, "staged-manifest.json");
    private bool _disposed;

    private async Task InstallStagedAtStartupAsync()
    {
        if (!File.Exists(CacheManifestPath) || PresetService.ReleasesPublicKey() is not { } key
            || Provisioning.Current?.Updates?.ReleasesUrl() is not { } url) { return; }
        try
        {
            await using var cached = File.OpenRead(CacheManifestPath);
            const int manifestLimit = 1024 * 1024;
            if (cached.Length is <= 0 or > manifestLimit) { return; }
            byte[] data = new byte[(int)cached.Length];
            await cached.ReadExactlyAsync(data).ConfigureAwait(true);
            var manifest = ReleaseManifest.Verified(data, key);
            if (!manifest.IsNewerThan(Installed) || !manifest.IsServedFrom(url)) { return; }
            var path = Path.Combine(UpdateHandoff.UpdatesDirectory, $"EliteSIP-{manifest.Version.ToString(3)}.exe");
            if (!File.Exists(path)) { return; }
            await using var file = File.OpenRead(path);
            if (file.Length != manifest.Size || !string.Equals(
                Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(true)),
                manifest.Sha256, StringComparison.OrdinalIgnoreCase) || _disposed || ReadyVersion is not null)
            {
                return;
            }

            _readyInstaller = path;
            ReadyVersion = manifest.Version;
            LastResult = Resources.Strings.Format("UpdatesReady", manifest.Version.ToString(3));
            _announce(manifest.Version.ToString(3));
            StatusChanged?.Invoke();
            if (_isBusy()) { Offer(); }
            else { InstallNow(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PanelLinkException)
        {
            _log($"обновление при запуске пропущено: {error.Message}");
        }
    }

    private void CacheManifest(byte[] data)
    {
        var path = CacheManifestPath;
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _log($"манифест для обновления при запуске не сохранён: {error.Message}");
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            { _log($"не удалён временный манифест: {cleanup.Message}"); }
        }
    }

    private void ScheduleOffer(TimeSpan delay)
    {
        _reminder.Stop();
        _reminder.Interval = delay < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : delay;
        _reminder.Start();
    }

    /// <summary>Оператор согласился, приложение уходит под установщик.</summary>
    private bool _isInstalling;

    public void Dispose()
    {
        _disposed = true;
        ShowOffer?.Invoke(null);
        _handoff.Stop();
        _cycle.Stop();
        _reminder.Stop();
    }

    private string? _installRequest;
    private long _installRequestedAt;

    private bool Install()
    {
        if (ReadyVersion is not { } version || UpdateHandoff.Request(version, _log) is not { } request)
        {
            return false;
        }

        _installRequest = request;
        _installRequestedAt = Stopwatch.GetTimestamp();
        _log($"обновление {version} передано обновляльщику; ждём готовности установки");
        LastResult = Resources.Strings.Get("UpdatesWaitingForTask");
        _handoff.Start();
        _ = Task.Run(() => UpdateHandoff.Trigger(_log));
        return true;
    }

    private void CheckInstallerReady()
    {
        if (Stopwatch.GetElapsedTime(_installRequestedAt) >= TimeSpan.FromMinutes(12))
        {
            _handoff.Stop();
            _installRequest = null;
            _isInstalling = false;
            DismissOffer();
            _log("установка не была готова за 12 минут; софтфон остаётся доступен");
            _cycle.Start();
            return;
        }

        if (_isBusy() || (_callEndedAt is { } ended && Stopwatch.GetElapsedTime(ended) < QuietAfterCall)
            || _installRequest is not { } request || !UpdateHandoff.IsInstallerReady(request))
        {
            return;
        }

        _handoff.Stop();
        _log("установщик готов; софтфон выходит после проверки занятости");
        PrepareForRestart?.Invoke();
    }

    private async Task TickAsync()
    {
        Reschedule();
        _schedule.NextUpdateCheckAt = DateTimeOffset.UtcNow + _cycle.Interval;

        // Строка на каждый такт, даже пустой: иначе проверить по журналу, что
        // такт вообще идёт и с каким шагом, было не по чему.
        _log($"такт обновлений и предустановок; следующий через {_cycle.Interval.TotalMinutes:0} мин");

        await CheckAsync(userInitiated: false).ConfigureAwait(true);

        // Предустановки — тем же тактом и после обновлений: если сейчас
        // окажется, что надо ставить новую версию, применять к старой ещё и
        // новую предустановку незачем.
        _alsoCheckPresets();
    }

    /// <summary>Ставит следующий такт: четыре часа плюс разброс.</summary>
    private void Reschedule()
    {
        var jitter = TimeSpan.FromSeconds(
            RandomNumberGenerator.GetInt32((int)CheckJitter.TotalSeconds));

        _cycle.Interval = CheckInterval + jitter;
    }

    private Task CheckAsync(bool userInitiated)
    {
        if (_running is { IsCompleted: false } running)
        {
            return running;
        }

        _running = RunCheckAsync(userInitiated);
        return _running;
    }

    private async Task RunCheckAsync(bool userInitiated)
    {
        if (_isChecking)
        {
            return;
        }

        var channel = Provisioning.Current?.Updates;
        var url = channel?.ReleasesUrl();
        // Ключ линии выпусков, а не панели: в бою это разные ключи, и до
        // 10 сентября 2026 порт путал их между собой.
        var publicKey = PresetService.ReleasesPublicKey();

        if (channel is null || url is null || publicKey is null)
        {
            LastResult = Resources.Strings.Get("UpdatesLineOff");
            return;
        }

        _isChecking = true;
        LastResult = Resources.Strings.Get("UpdatesChecking");

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation(
                "Authorization", Provisioning.BasicHeader(channel.User, channel.Password));

            using CancellationTokenSource deadline = new(ChannelRequest.Timeout);
            using var response = await ChannelRequest.Client.SendAsync(request, deadline.Token)
                .ConfigureAwait(true);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                _log($"обновления: канал ответил {(int)response.StatusCode}");
                LastResult = Resources.Strings.Format("PresetsChannelSaid", (int)response.StatusCode);
                return;
            }

            var data = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(true);
            var manifest = ReleaseManifest.Verified(data, publicKey);

            if (!manifest.IsNewerThan(Installed))
            {
                _readyInstaller = null;
                ReadyVersion = null;
                ShowOffer?.Invoke(null);
                LastResult = Resources.Strings.Get("UpdatesUpToDate");

                if (userInitiated)
                {
                    _log($"обновления: установлена свежая версия {Installed.ToString(3)}");
                }

                return;
            }

            // Уже скачанное не качается второй раз: между тактами предложение
            // может просто ждать ответа оператора.
            if (ReadyVersion == manifest.Version && _readyInstaller is not null)
            {
                CacheManifest(data);
                LastResult = Resources.Strings.Format("UpdatesReady", manifest.Version.ToString(3));
                Offer();
                return;
            }

            // Установщик — только с того же хоста, что и манифест: качается он с
            // парой Basic, а отдавать её чужому хосту нельзя (разбор — у
            // `ReleaseManifest.IsServedFrom`).
            if (!manifest.IsServedFrom(url))
            {
                _log($"обновления: {manifest.Version.ToString(3)} лежит на другом хосте "
                    + $"({manifest.Url.GetLeftPart(UriPartial.Authority)}), чем манифест "
                    + $"({url.GetLeftPart(UriPartial.Authority)}) — не качаю");
                LastResult = Resources.Strings.Get("UpdatesDownloadFailed");
                return;
            }

            _log($"обновления: есть {manifest.Version.ToString(3)}, качаем");
            LastResult = Resources.Strings.Format("UpdatesDownloading", manifest.Version.ToString(3), 0, Megabytes(manifest.Size));

            // Свой срок, а не общий: тем же двадцатисекундным мерялась закачка
            // в полсотни мегабайт и обрывалась на девятнадцатой секунде.
            using CancellationTokenSource download = new(ChannelRequest.DownloadTimeout);

            var installer = await DownloadAsync(manifest, channel, download.Token).ConfigureAwait(true);
            if (installer is null)
            {
                LastResult = Resources.Strings.Get("UpdatesDownloadFailed");
                return;
            }

            CacheManifest(data);
            _readyInstaller = installer;
            ReadyVersion = manifest.Version;
            LastResult = Resources.Strings.Format("UpdatesReady", manifest.Version.ToString(3));

            _log($"обновление {manifest.Version.ToString(3)} скачано и проверено");
            _announce(manifest.Version.ToString(3));

            Offer();
        }
        catch (PanelLinkException error)
        {
            // Подпись не сошлась — манифест отбрасывается целиком и молча не
            // остаётся: подделанный байт обязан быть виден в журнале.
            _log($"обновления ОТБРОШЕНЫ: {error.Message}");
            LastResult = Resources.Strings.Get("PresetsSignatureFailed");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            _log($"обновления: канал недоступен — {error.Message}");
            LastResult = Resources.Strings.Get("PresetsChannelDown");
        }
        finally
        {
            _isChecking = false;
            StatusChanged?.Invoke();
        }
    }

    /// <summary>
    /// Качает установщик и сверяет его с отпечатком из манифеста.
    /// </summary>
    ///
    /// <remarks>
    /// Сверка обязательна и делается до того, как файл кто-нибудь запустит:
    /// подпись манифеста говорит, что отпечаток наш, а отпечаток — что файл тот
    /// самый. Не сошёлся — файл стирается тут же: оставленный на диске
    /// установщик неизвестного происхождения хуже, чем отсутствие обновления.
    /// </remarks>
    /// <summary>Байты в мегабайтах, целыми: «23 из 54 МБ».</summary>
    private static long Megabytes(long bytes) => (bytes + 524_288) / 1_048_576;

    /// <summary>
    /// Убирает из каталога обмена скачанные выпуски, которые больше не нужны.
    /// </summary>
    ///
    /// <param name="keep">какие версии оставить.</param>
    ///
    /// <remarks>
    /// <b>Чистит приложение, а не обновляльщик, и это намеренно.</b> Каталог
    /// обмена открыт оператору на запись, и файлы в нём — его. Всё, что SYSTEM
    /// удалял бы по такому пути, он удалял бы по пути, который оператор может
    /// подменить связкой на чужой файл; за собой же он убирает в своём каталоге,
    /// куда оператор не пишет.
    ///
    /// Занятый файл пропускается молча: его прямо сейчас читает обновляльщик,
    /// и следующая уборка застанет его свободным.
    /// </remarks>
    private void PruneStaged(Func<Version, bool> keep)
    {
        string[] staged;
        try
        {
            var directory = UpdateHandoff.UpdatesDirectory;

            staged = Directory.Exists(directory)
                ? Directory.GetFiles(directory, "EliteSIP-*.exe")
                : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in staged)
        {
            const string prefix = "EliteSIP-";
            var name = Path.GetFileNameWithoutExtension(file);

            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !Version.TryParse(name[prefix.Length..], out var version)
                || keep(version))
            {
                continue;
            }

            try
            {
                File.Delete(file);
                _log($"обновления: убран скачанный выпуск {version.ToString(3)}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Занят или закрыт — уберём в следующий раз.
            }
        }
    }

    private async Task<string?> DownloadAsync(
        ReleaseManifest manifest,
        Provisioning.UpdateChannel channel,
        CancellationToken cancellation)
    {
        // В общий каталог, а не в профиль пользователя: отсюда выпуск заберёт
        // обновляльщик, работающий от SYSTEM, а до профиля оператора ему не
        // дотянуться — у SYSTEM свой. Файл здесь остаётся данными: запускать его
        // не будет ни приложение, ни обновляльщик, пока тот не перенесёт его в
        // `Program Files`, проверив подпись заново.
        var directory = UpdateHandoff.UpdatesDirectory;

        var path = Path.Combine(directory, $"EliteSIP-{manifest.Version.ToString(3)}.exe");

        try
        {
            Directory.CreateDirectory(directory);

            if (File.Exists(path))
            {
                await using var cached = File.OpenRead(path);
                if (cached.Length == manifest.Size
                    && string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(cached, cancellation).ConfigureAwait(true)),
                        manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    _log($"обновление {manifest.Version.ToString(3)} взято из проверенного локального файла");
                    return path;
                }
            }

            using HttpRequestMessage request = new(HttpMethod.Get, manifest.Url);
            request.Headers.TryAddWithoutValidation(
                "Authorization", Provisioning.BasicHeader(channel.User, channel.Password));

            // Заголовки — отдельно от тела: ответ читается потоком, кусками,
            // чтобы было что показать по ходу и было по чему заметить простой.
            using var response = await ChannelRequest.Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation)
                .ConfigureAwait(true);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                _log($"обновления: установщик не отдан, канал ответил {(int)response.StatusCode}");
                return null;
            }

            var total = response.Content.Headers.ContentLength ?? manifest.Size;
            var version = manifest.Version.ToString(3);

            await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(true);
            using MemoryStream buffer = new(total > 0 ? (int)Math.Min(total, int.MaxValue) : 0);

            var chunk = new byte[81920];
            var lastShown = DateTime.MinValue;

            while (true)
            {
                // Свой срок на каждый кусок: простой дольше минуты — это
                // оборванная связь, а не медленный канал.
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                stall.CancelAfter(StallTimeout);

                int read;
                try
                {
                    read = await body.ReadAsync(chunk, stall.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    _log($"обновления: закачка стоит дольше {StallTimeout.TotalSeconds:0} с "
                        + $"на {Megabytes(buffer.Length)} из {Megabytes(total)} МБ — обрываю");
                    throw new IOException("канал перестал отдавать данные");
                }

                if (read == 0)
                {
                    break;
                }

                buffer.Write(chunk, 0, read);

                // Не на каждый кусок: сотня обновлений надписи в секунду —
                // это занятый поток интерфейса, а глазу хватает двух.
                if (DateTime.UtcNow - lastShown > TimeSpan.FromMilliseconds(500))
                {
                    lastShown = DateTime.UtcNow;
                    LastResult = Resources.Strings.Format(
                        "UpdatesDownloading", version, Megabytes(buffer.Length), Megabytes(total));
                }
            }

            var bytes = buffer.ToArray();
            var digest = Convert.ToHexString(SHA256.HashData(bytes));

            if (!string.Equals(digest, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                _log("обновления ОТБРОШЕНЫ: отпечаток установщика не сошёлся");
                return null;
            }

            await File.WriteAllBytesAsync(path, bytes, cancellation).ConfigureAwait(true);

            // Прежние скачанные больше не пригодятся: обновляльщик ставит ровно
            // то, что объявлено манифестом, а манифест теперь называет этот
            // файл.
            PruneStaged(version => version == manifest.Version);

            return path;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException
                                          or IOException or UnauthorizedAccessException)
        {
            _log($"обновления: установщик не скачался — {error.Message}");

            try
            {
                File.Delete(path);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // Недокачанный файл переживёт себя до следующей закачки — она
                // перезапишет его целиком.
            }

            return null;
        }
    }
}
