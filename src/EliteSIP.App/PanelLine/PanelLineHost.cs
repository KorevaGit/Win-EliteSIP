using System.IO;
using System.Windows.Threading;
using EliteSIP.AdminAccess;
using EliteSIP.App.Settings;
using EliteSIP.PanelLink;

namespace EliteSIP.App.PanelLine;

/// <summary>
/// Линия Spark целиком: конфигурация машины, предустановки, отзыв и
/// регистрация ключа.
/// </summary>
///
/// <remarks>
/// <para>
/// С 0.1.58 машина живёт по схеме «привязка по машине»: ключей активации нет,
/// номер, SIP-пароль, площадку, предустановку и пароль настроек присылает
/// Spark конфигурацией <c>config/&lt;id&gt;</c>. Раз в пятнадцать минут (и при
/// запуске) линия спрашивает <c>config/</c> и <c>revoked/</c>; файл
/// предустановок — по-прежнему в общем двухчасовом такте с обновлениями.
/// </para>
/// <para>
/// <b>Оффлайн.</b> Машина, на которой в «Управлении» сохранили правки,
/// перестаёт слушать Spark: конфигурация и предустановки не применяются,
/// отзыв — применяется всё равно. Вернуть её — <see cref="ReturnOnline"/>.
/// </para>
/// <para>
/// Всё приехавшее применяется на потоке окна: запросы идут на пуле, а
/// применение трогает настройки, телефон и окна — и сброс по отзыву закрывает
/// приложение, чего с чужого потока не сделать.
/// </para>
/// </remarks>
internal sealed class PanelLineHost : IDisposable
{
    private readonly AppSettings _settings;
    private readonly AdminAccessState _access;
    private readonly Action<string> _log;
    private readonly Func<bool> _isBlocked;
    private readonly Dispatcher _dispatcher;

    private readonly PresetService _presets;
    private readonly MachineService _machine;
    private readonly WorkFormatSync _workFormatSync;

    private readonly DispatcherTimer _machineTimer;

    /// <summary>
    /// Конфигурация, пришедшая посреди разговора или при открытом «Управлении».
    /// </summary>
    ///
    /// <remarks>
    /// Только в памяти: закроют приложение — та же ревизия приедет следующим
    /// опросом, потому что применённой она не записана.
    /// </remarks>
    private MachineConfig? _deferredConfig;

    /// <summary>Отзыв, пришедший посреди разговора: сбросить сразу после него.</summary>
    private Revocation? _deferredRevocation;

    private readonly Action _reset;

    internal PanelLineHost(
        AppSettings settings,
        AdminAccessState access,
        Func<bool> isBlocked,
        Action reset,
        Action<string> log)
    {
        _settings = settings;
        _access = access;
        _isBlocked = isBlocked;
        _reset = reset;
        _log = log;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _workFormatSync = new WorkFormatSync(settings.Panel, SendWorkFormatRequestAsync, log);

        _presets = new PresetService(() => _settings, ApplyPreset, isBlocked, log, ApplyQueues, ApplyCallFilter);
        _presets.NoteContact = () => _settings.Panel.LastContactAt = DateTimeOffset.UtcNow;

        _machine = new MachineService(
            () => _settings,
            access => OnUi(() => ApplyMachineAccess(access)),
            revocation => OnUi(() => ResetByRevocation(revocation)),
            log)
        {
            ApplyConfig = config => OnUi(() => ReceiveConfig(config)),
        };
        _machine.CollectSupport = request => OnUi(() => _ = SendSupportArchiveAsync(request));

        // Пятнадцать минут: столько ждёт правка сотрудника в Spark и столько же
        // живёт отвязанная машина. Предустановки — в общем двухчасовом такте с
        // обновлениями (`UpdateService`): канал один, и два независимых срока
        // на нём разошлись бы через полгода.
        _machineTimer = new DispatcherTimer { Interval = MachineService.RevocationInterval };
        _machineTimer.Tick += async (_, _) =>
        {
            _log($"такт конфигурации, предустановки и отзыва; следующий через {MachineService.RevocationInterval.TotalMinutes:0} мин");
            await CheckMachineAsync().ConfigureAwait(true);

            // Предустановка — тем же тактом. Клавиши, адреса и автоподъём живут
            // в ней, а не в конфигурации машины, и с двухчасовым тактом правка в
            // Spark доезжала до двух часов: 30 сентября 2026 убранная кнопка
            // осталась на панели после такта конфигурации. Запрос дешёвый —
            // файл не меняется, и ответ приходит тем же, что уже применён.
            await _presets.CheckAsync().ConfigureAwait(true);
            await ApplyWallpaperAsync().ConfigureAwait(true);
        };
    }

    internal Action<bool, string?>? Report
    {
        get => _presets.Report;
        set => _presets.Report = value;
    }

    /// <summary>
    /// Перерегистрироваться: сменились номер, SIP-пароль, площадка или адрес
    /// АТС. Ставит приложение — телефон его.
    /// </summary>
    internal Action<string>? Reregister { get; set; }

    /// <summary>Сказать в панели «Администратор сменил номер: 205».</summary>
    internal Action<string>? AnnounceNumber { get; set; }

    /// <summary>Сменилось что-то, что показывают окна: онлайн, оффлайн, ревизии.</summary>
    internal event Action? StateChanged;

    internal void Start()
    {
        _machineTimer.Start();
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        await RegisterLegacyMachineAsync().ConfigureAwait(true);
        await CheckMachineAsync().ConfigureAwait(true);
        await CheckAsync().ConfigureAwait(true);
    }

    private readonly MachineRecovery _recovery = new();

    /// <summary>Общий двухчасовой такт и кнопка «Проверить настройки сейчас».</summary>
    internal async Task CheckAsync()
    {
        await _presets.CheckAsync().ConfigureAwait(true);
        await ApplyWallpaperAsync().ConfigureAwait(true);

        // Доступ старого образца нужен только машинам, поднятым ключом, пока
        // они не зарегистрировали свой ключ: остальным пароль настроек
        // приходит конфигурацией.
        if (!_settings.Panel.MachineKeyRegistered && !_settings.Panel.IsOffline)
        {
            await _machine.CheckAccessAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Свои объекты: конфигурация и отзыв.</summary>
    internal async Task CheckMachineAsync()
    {
        await _machine.CheckRevocationAsync().ConfigureAwait(true);
        await _recovery.CheckAsync(_settings, _log).ConfigureAwait(true);

        if (!_settings.Panel.IsOffline)
        {
            await _workFormatSync.SendAsync().ConfigureAwait(true);
            await _machine.CheckConfigAsync().ConfigureAwait(true);
            if (_disposed) { return; }
            await _machine.CheckSupportAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Собрать архив журналов в файл по этому пути — то же, что кнопка
    /// «Собрать журналы» в настройках. Ставит приложение: из чего собирается
    /// архив, знает оно.
    /// </summary>
    internal Func<string, Task>? BuildSupportArchive { get; set; }

    /// <summary>Больше сервер обновлений не примет (<c>maxSupportArchive</c>).</summary>
    internal const long MaxSupportArchive = 32L << 20;

    private bool _sendingSupport;

    /// <summary>
    /// Молча собрать архив по просьбе Spark и отправить его на сервер обновлений.
    /// </summary>
    ///
    /// <remarks>
    /// Человеку за машиной не показывается ничего: архив нужен техподдержке, а
    /// не ему, и окно посреди смены сбивало бы с разговора. След остаётся в
    /// журнале машины, который видит Spark. Архив собирается в каталоге
    /// настроек, а не во временном: там он закрыт правами пользователя, и
    /// удаляется сразу после отправки. Не ушёл — следующий такт попробует снова,
    /// пока запрос не истёк.
    /// </remarks>
    private async Task SendSupportArchiveAsync(SupportRequest request)
    {
        var panel = _settings.Panel;
        if (_sendingSupport || _disposed || BuildSupportArchive is null
            || string.Equals(request.RequestID, panel.SentSupportRequest, StringComparison.Ordinal))
        {
            return;
        }

        if (request.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _log($"запрос архива {request.RequestID[..8]} истёк — не отправляется");
            return;
        }

        var channelKey = panel.ChannelKey();
        var url = Provisioning.Current?.Updates?.SupportUploadUrl(request.RequestID);
        if (channelKey is null || url is null)
        {
            return;
        }

        _sendingSupport = true;
        var directory = Path.GetDirectoryName(AppSettings.DefaultPath)!;
        var path = Path.Combine(directory, $"support-{request.RequestID}.zip");
        try
        {
            // Архив, оставшийся от отправки, которую оборвало закрытие
            // приложения: в нём журналы, и лежать на диске ему незачем.
            foreach (var stale in Directory.GetFiles(directory, "support-*.zip"))
            {
                File.Delete(stale);
            }

            _log($"Spark просит архив для техподдержки ({request.RequestID[..8]}) — собираем");
            await BuildSupportArchive(path).ConfigureAwait(true);
            var size = new FileInfo(path).Length;
            if (size > MaxSupportArchive)
            {
                // Повтор дал бы тот же размер: запрос считается отвеченным.
                panel.SentSupportRequest = request.RequestID;
                ClientEventLog.Shared.Record(ClientEventLog.Kind.Error, ClientEventLog.Level.Warning,
                    $"Архив для техподдержки не отправлен: {size / (1 << 20)} МБ, больше предела 32 МБ");
                return;
            }

            await using var file = File.OpenRead(path);
            using var content = new System.Net.Http.StreamContent(file);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
            using var message = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, url) { Content = content };
            ChannelRequest.Authorize(message, panel.InstallationID, channelKey);
            ChannelRequest.Describe(message, panel.AppliedRevision, panel.AppliedConfigRevision);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var response = await ChannelRequest.Client.SendAsync(message, deadline.Token).ConfigureAwait(true);

            switch (response.StatusCode)
            {
                case System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.OK:
                    panel.SentSupportRequest = request.RequestID;
                    _log($"архив для техподдержки отправлен: {size / 1024} КБ");
                    ClientEventLog.Shared.Record(ClientEventLog.Kind.Config, ClientEventLog.Level.Info,
                        $"Архив для техподдержки отправлен по запросу Spark ({Math.Max(1, size / 1024)} КБ)");
                    break;

                case System.Net.HttpStatusCode.NotFound:
                    // Запрос уже снят: истёк в Spark или машину отвязали.
                    panel.SentSupportRequest = request.RequestID;
                    _log("архив для техподдержки: запрос на сервере уже снят");
                    break;

                default:
                    _log($"архив для техподдержки: сервер ответил {(int)response.StatusCode}, повтор следующим тактом");
                    break;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            _log($"архив для техподдержки не отправлен: {error.Message}; повтор следующим тактом");
        }
        finally
        {
            _sendingSupport = false;
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<System.Net.HttpStatusCode> SendWorkFormatRequestAsync(WorkFormatSync.Request change, CancellationToken cancellationToken)
    {
        var address = new Uri(Provisioning.Current?.PairBase ?? new Uri(Provisioning.DefaultPairUrl), "api/pair/work-format");
        if (address.Scheme != Uri.UriSchemeHttps) { throw new System.Net.Http.HttpRequestException("Spark requires HTTPS"); }
        using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, address);
        ChannelRequest.Authorize(request, change.InstallationID, change.Key);
        request.Content = System.Net.Http.Json.JsonContent.Create(new { work_format = change.Format });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ChannelRequest.Timeout);
        using var response = await ChannelRequest.Client.SendAsync(request, deadline.Token).ConfigureAwait(false);
        return response.StatusCode;
    }

    /// <summary>
    /// Вернуть машину из оффлайна под Spark — кнопка «Вернуться в онлайн».
    /// </summary>
    ///
    /// <remarks>
    /// Ревизии обнуляются намеренно: обычное правило «применяем то, что новее
    /// применённого» не вернуло бы ничего — за время оффлайна ревизия в Spark
    /// могла не меняться, а местные правки накопились. Запрос идёт сразу, а не
    /// через пятнадцать минут и не через два часа.
    /// </remarks>
    internal async Task ReturnOnline()
    {
        if (!_settings.Panel.HasChannelKey)
        {
            return;
        }

        _settings.Panel.Mode = PanelMode.Managed;
        _settings.Panel.WantsResync = true;
        _settings.Panel.PendingWorkFormat = string.Empty;
        _settings.Panel.AppliedConfigRevision = 0;
        _log("машина возвращена в онлайн: местные правки заменит Spark");
        StateChanged?.Invoke();

        await CheckMachineAsync().ConfigureAwait(true);
        await CheckAsync().ConfigureAwait(true);
    }

    internal void HostBecameIdle()
    {
        if (_deferredRevocation is { } revocation)
        {
            _deferredRevocation = null;
            ResetByRevocation(revocation);
            return;
        }

        if (_deferredConfig is { } config)
        {
            _deferredConfig = null;
            ReceiveConfig(config);
        }

        _presets.HostBecameIdle();
    }

    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        _machineTimer.Stop();
        _workFormatSync.Dispose();
    }

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    /// <summary>
    /// Машина, поднятая ключом активации: зарегистрировать свой ключ машины.
    /// </summary>
    ///
    /// <remarks>
    /// Ключ сохраняется до запроса, а повтор предъявляет тот же: Spark
    /// принимает его один раз. Не вышло по сети — повтор на следующем запуске;
    /// 401 — ключ канала не тот или машину отвязали, и тогда её судьбу решит
    /// отзыв, а не этот код.
    /// </remarks>
    private async Task RegisterLegacyMachineAsync()
    {
        var panel = _settings.Panel;
        if (!panel.HasChannelKey || panel.MachineKeyRegistered)
        {
            return;
        }

        var channelKey = panel.ChannelKey();
        if (channelKey is null)
        {
            return;
        }

        var stored = panel.MachineKey();
        var machine = stored is null ? MachineKeyPair.Generate() : MachineKeyPair.FromBase64(stored);
        if (stored is null)
        {
            panel.SetMachineKey(machine.PrivateKeyBase64);
        }

        var outcome = await SparkPairing
            .RegisterMachineAsync(panel.InstallationID, channelKey, machine, CancellationToken.None)
            .ConfigureAwait(true);

        if (outcome is MachineRegistration.Registered)
        {
            panel.MachineKeyRegistered = true;
        }

        _log(outcome switch
        {
            MachineRegistration.Registered => "ключ машины зарегистрирован в Spark: дальше номер и настройки приходят конфигурацией",
            MachineRegistration.Rejected => "Spark не принял ключ канала при регистрации ключа машины (401) — машину отвязали или ключ не тот",
            _ => "регистрация ключа машины не дошла до Spark — повтор при следующем запуске",
        });
    }

    private void ReceiveConfig(MachineConfig config)
    {
        var panel = _settings.Panel;

        if (panel.IsOffline)
        {
            return;
        }

        // Старше применённой — никогда: это откат. Та же ревизия — только если
        // поменялось содержимое: Spark ограничивает смену номера, и правка,
        // вышедшая без подъёма ревизии, иначе не доезжала бы вовсе. У файла,
        // записанного до 0.1.65, отпечатка нет — запоминаем, не применяя.
        var fingerprint = config.Fingerprint();
        var sameRevisionEdited = config.Revision == panel.AppliedConfigRevision
            && panel.AppliedConfigFingerprint.Length > 0
            && panel.AppliedConfigFingerprint != fingerprint;

        if (config.Revision <= panel.AppliedConfigRevision && !sameRevisionEdited)
        {
            NoteStaleConfig(config.Revision);

            if (config.Revision == panel.AppliedConfigRevision && panel.AppliedConfigFingerprint.Length == 0)
            {
                panel.AppliedConfigFingerprint = fingerprint;
            }

            panel.LastContactAt = DateTimeOffset.UtcNow;
            return;
        }

        if (sameRevisionEdited)
        {
            _log($"конфигурация {config.Revision}: содержимое сменилось без подъёма ревизии — применяется");
        }

        if (_isBlocked())
        {
            _deferredConfig = config;
            _log($"конфигурация {config.Revision} ждёт: разговор или открытое «Управление»");
            return;
        }

        var numberBefore = _settings.Account.Username;
        var presetBefore = panel.PresetName.Length > 0 ? panel.PresetName : panel.PresetID;

        var change = _settings.Apply(config, _access, _log);
        _log($"конфигурация {config.Revision} применена: номер {config.Number}");
        StateChanged?.Invoke();

        if (change.PresetChanged)
        {
            ClientEventLog.Shared.Record(
                ClientEventLog.Kind.Config,
                ClientEventLog.Level.Info,
                $"Сменена предустановка: «{presetBefore}» → «{config.PresetName}»");
        }

        var numberNow = _settings.Account.Username;
        if (numberBefore.Length > 0 && numberBefore != numberNow)
        {
            ClientEventLog.Shared.Record(
                ClientEventLog.Kind.Config,
                ClientEventLog.Level.Info,
                $"Сменён номер: {numberBefore} → {numberNow}");
        }

        if (change.NewNumber is { } number)
        {
            AnnounceNumber?.Invoke(number);
        }

        if (_settings.Panel.ApplyRenderingAssignment())
        {
            _log($"Spark: назначена отрисовка {_settings.Panel.SelectedRendering}");
        }

        if (!ApplyAudioBackend() && change.RegistrationChanged)
        {
            Reregister?.Invoke("конфигурация из Spark");
        }

        // Другая предустановка — сейчас, а не через два часа.
        if (change.PresetChanged)
        {
            _ = _presets.CheckAsync();
        }
    }

    /// <summary>
    /// Конфигурация старше применённой: сказать один раз, и в Spark тоже.
    /// </summary>
    ///
    /// <remarks>
    /// Отказ правильный — так старую подписанную конфигурацию нельзя подсунуть
    /// повторно. Но молча отказывать нельзя: такое бывает и честно, когда
    /// счётчик в Spark сбросился (восстановление базы, пересозданная запись
    /// машины), и тогда машина больше не примет ни одной правки, а снаружи
    /// это не видно. Равная ревизия — обычный повторный опрос, о ней молчим.
    /// Как на macOS с 0.1.65.
    /// </remarks>
    private void NoteStaleConfig(int revision)
    {
        var applied = _settings.Panel.AppliedConfigRevision;
        if (revision >= applied || _reportedStaleRevision == revision)
        {
            return;
        }

        _reportedStaleRevision = revision;
        _log($"конфигурация из Spark отклонена: ревизия {revision} меньше применённой {applied}");
        ClientEventLog.Shared.Record(
            ClientEventLog.Kind.Config,
            ClientEventLog.Level.Warning,
            $"Конфигурация отклонена: ревизия {revision} меньше применённой {applied}. "
                + $"Новые настройки из Spark не применятся, пока ревизия не станет больше {applied}");
    }

    /// <summary>О какой устаревшей ревизии уже сказали. Только в памяти: после перезапуска — ещё раз.</summary>
    private int? _reportedStaleRevision;

    private void ApplyQueues(PresetBundle.QueueBlock queues)
    {
        _settings.Apply(queues);
        _log($"подписи раздач применены: ревизия {queues.Revision}, правил {queues.Titles.Count}");
        StateChanged?.Invoke();
    }

    private void ApplyCallFilter(PresetBundle.FilterBlock filter)
    {
        _settings.Apply(filter);
        _log($"фильтр входящих применён: ревизия {filter.Revision}, правил {filter.Rules.Count}, "
            + $"для этой машины {(_settings.CallFilter.IsActiveFor(_settings.Panel.PresetID) ? "включён" : "выключен")}");
        StateChanged?.Invoke();
    }

    private void ApplyPreset(PresetBundle.Entry entry)
    {
        var wasResync = _settings.Panel.WantsResync;

        // Возврат в онлайн возвращает и площадку, переставленную на месте
        // поверх закрепления. Конфигурация делает то же самое, но может и не
        // дойти, а переприменённая предустановка с прежней площадкой оставила
        // бы менеджера там, откуда Spark его убрал. До `domainBefore`: смена
        // площадки сама пересчитывает адрес и переподключает, и второй
        // перерегистрации ниже незачем.
        if (wasResync && _settings.Panel.LockedSite is { } locked && locked != _settings.Account.Site)
        {
            _settings.Account.Site = locked;
            _log($"площадка возвращена к закреплённой в Spark: {(locked is WorkplaceSite.Remote ? "из дома" : "офис")}");
        }

        var domainBefore = _settings.Account.Domain;

        _settings.Apply(ManagedFields.Parse(entry.Fields));

        _settings.Panel.PresetName = entry.Name;
        _settings.Panel.AppliedRevision = entry.Revision;
        _settings.Panel.AppliedAt = DateTimeOffset.UtcNow;

        // Просьба выполнена — снимается здесь и только здесь. Оставленный
        // признак означал бы, что машина переприменяет предустановку каждые два
        // часа, затирая ей же разрешённое локальное.
        _settings.Panel.WantsResync = false;

        // Адрес регистрации — из пары адресов предустановки по площадке. До
        // 0.1.58 предустановка меняла пару адресов, а регистрация оставалась на
        // прежнем: новый адрес АТС начинал работать только после перезапуска.
        var wanted = _settings.Account.Site is WorkplaceSite.Remote
            ? _settings.Pbx.RemoteAddress
            : _settings.Pbx.OfficeAddress;

        if (wanted.Length > 0)
        {
            _settings.Account.Domain = wanted;
        }

        // И у неактивных профилей: иначе переключение на второй номер
        // регистрировалось бы по прежнему адресу АТС.
        foreach (var profile in _settings.Profiles)
        {
            var address = profile.Site is WorkplaceSite.Remote ? _settings.Pbx.RemoteAddress : _settings.Pbx.OfficeAddress;
            if (address.Length > 0)
            {
                profile.Domain = address;
            }
        }

        ClientEventLog.Shared.Record(
            ClientEventLog.Kind.Config,
            ClientEventLog.Level.Info,
            $"Применена предустановка «{entry.Name}», ревизия {entry.Revision}");

        _log(wasResync
            ? $"предустановка переприменена по просьбе машины: «{entry.Name}», ревизия {entry.Revision}"
            : $"предустановка применена: «{entry.Name}», ревизия {entry.Revision}");

        StateChanged?.Invoke();

        if (!ApplyAudioBackend() && _settings.Account.Domain != domainBefore)
        {
            Reregister?.Invoke("предустановка Spark");
        }
    }

    internal Action? AudioRestartRequested { get; init; }

    private bool ApplyAudioBackend()
    {
        if (!_settings.Panel.ApplyAudioAssignment()) { return false; }
        _log($"Spark: выбран аудиорежим {_settings.Panel.SelectedAudioBackend}, требуется перезапуск");
        AudioRestartRequested?.Invoke();
        return true;
    }

    private bool _wallpaperInFlight;
    private (string Assignment, string Message)? _lastWallpaperResult;

    private void ReportWallpaper(string assignment, string message)
    {
        var result = (assignment, message);
        if (_lastWallpaperResult == result) { return; }
        _lastWallpaperResult = result;
        ClientEventLog.Shared.Record(ClientEventLog.Kind.Wallpaper, ClientEventLog.Level.Info, message);
        _log($"Spark: {message}");
    }

    private async Task ApplyWallpaperAsync()
    {
        var panel = _settings.Panel;
        var appearance = _settings.Appearance;
        if (_disposed || _wallpaperInFlight || _isBlocked() || panel.IsOffline || panel.AppliedConfigRevision <= 0
            || panel.EffectiveWallpaper is not { } digest)
        {
            _lastWallpaperResult = null;
            return;
        }

        if (appearance.HasBackgroundImage && !appearance.UsesSparkWallpaper)
        {
            ReportWallpaper(digest, "У пользователя свои обои. Фон сохранён");
            return;
        }

        if (digest == DesktopPolicy.RemoveWallpaper)
        {
            bool removed = appearance.RemoveSparkWallpaper();
            ReportWallpaper(digest, removed || _lastWallpaperResult is { Message: "Обои Spark убраны" }
                ? "Обои Spark убраны" : "Фон отсутствует");
            return;
        }

        if (appearance.SparkWallpaperHandled || appearance.HasBackgroundImage || panel.ChannelKey() is not { } key
            || Provisioning.Current?.Updates?.MachineUrl("wallpapers", digest) is not { } url)
        {
            return;
        }

        _wallpaperInFlight = true;
        string temporary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"elitesip-wallpaper-{Guid.NewGuid():N}");
        try
        {
            using var timeout = new CancellationTokenSource(ChannelRequest.Timeout);
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            ChannelRequest.Authorize(request, panel.InstallationID, key);
            using var response = await ChannelRequest.Client.SendAsync(request,
                System.Net.Http.HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(true);
            response.EnsureSuccessStatusCode();
            const int limit = 5 * 1024 * 1024;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(true);
            byte[] data = new byte[limit + 1];
            int count = await stream.ReadAtLeastAsync(data, data.Length, false, timeout.Token).ConfigureAwait(true);
            if (count > limit || !string.Equals(
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data.AsSpan(0, count))),
                digest, StringComparison.OrdinalIgnoreCase))
            {
                throw new System.IO.InvalidDataException("Содержимое обоев не совпадает с назначением Spark");
            }

            await System.IO.File.WriteAllBytesAsync(temporary, data.AsMemory(0, count), timeout.Token).ConfigureAwait(true);
            if (_disposed || _isBlocked() || panel.IsOffline || appearance.HasBackgroundImage
                || appearance.SparkWallpaperHandled || panel.EffectiveWallpaper != digest) { return; }
            EliteSIP.App.Theme.BackgroundImages.Import(temporary, EliteSIP.App.Theme.BackgroundImages.SparkPath);
            appearance.ApplySparkWallpaper(EliteSIP.App.Theme.BackgroundImages.SparkPath);
            _settings.Save();
            ReportWallpaper(digest, "Обои Spark применены с темой «Цвета обоев»");
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException
            or System.Net.Http.HttpRequestException or OperationCanceledException or NotSupportedException
            or System.IO.FileFormatException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            _log($"Spark: стартовые обои пока не применены ({error.Message})");
        }
        finally
        {
            _wallpaperInFlight = false;
            try { System.IO.File.Delete(temporary); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            { _log($"Spark: не удалён временный файл обоев ({error.Message})"); }
        }
    }

    private void ApplyMachineAccess(MachineAccess access)
    {
        if (access.AdminPassword.Length == 0 || _settings.Panel.IsOffline)
        {
            return;
        }

        if (_settings.Admin.ToCredential()?.Matches(access.AdminPassword) is true)
        {
            return;
        }

        try
        {
            // Не через `SetPassword`: тот требует открытого режима — иначе
            // кнопка «сменить пароль» была бы обходом пароля. Здесь пароль
            // меняет не человек за столом, а Spark.
            var credential = AdminCredential.Create(access.AdminPassword);
            _settings.Admin.From(credential);
            _access.Restore(credential);

            _log("административный пароль приехал из Spark");
        }
        catch (AdminAccessException error)
        {
            _log($"административный пароль из Spark не применён: {error.Message}");
        }
    }

    private void ResetByRevocation(Revocation revocation)
    {
        if (_isBlocked())
        {
            // Отложенный сброс держится в памяти и срабатывает сразу по концу
            // разговора, а не через пятнадцать минут следующего опроса.
            _deferredRevocation = revocation;
            _log($"машина отвязана в Spark, сброс ждёт конца разговора: {revocation.InstallationID}");
            return;
        }

        // Строка пишется до сброса, хотя журнал он и стирает: в те несколько
        // мгновений, что она живёт, её видит открытая «Диагностика».
        _log($"машина отвязана в Spark — полная чистка: {revocation.InstallationID}");

        _reset();
    }
}

/// <summary>Полный сброс машины: по отзыву и по кнопке.</summary>
internal static class MachineReset
{
    /// <summary>
    /// Стирает всё, что машина накопила.
    /// </summary>
    ///
    /// <remarks>
    /// Файлами, а не обнулением объектов в памяти: история и журнал живут в
    /// своих файлах, и обход по настройкам их не тронул бы. Что не стёрлось —
    /// пишется в возвращаемый список, но чистка от этого не останавливается:
    /// занятый журнал не повод оставить на диске пароль SIP.
    ///
    /// Ключи машины и канала уходят вместе с настройками и <c>pairing.json</c>:
    /// после сброса машина показывает новый код и привязывается заново.
    /// </remarks>
    internal static IReadOnlyList<string> Wipe()
        => Wipe(Path.GetDirectoryName(AppSettings.DefaultPath)!);

    internal static IReadOnlyList<string> Wipe(string directory)
    {
        directory = Path.GetFullPath(directory);
        var failures = new List<string>();

        foreach (var name in new[]
        {
            Path.GetFileName(AppSettings.DefaultPath) + AppSettings.RecoverySuffix,
            Path.GetFileName(AppSettings.DefaultPath) + AppSettings.RecoverySuffix + ".tmp",
            Path.GetFileName(AppSettings.DefaultPath) + AppSettings.UnreadableSuffix,
            Path.GetFileName(AppSettings.DefaultPath) + ".tmp",
            Path.GetFileName(AppSettings.DefaultPath),
            PairingStore.FileName,
            "history.db",
            "history.db-wal",
            "history.db-shm",
            "history.db.pending",
            "history.db.pending.tmp",
            "activation-draft.dat",
            Shell.RuntimeDiagnostics.NetworkFile,
            Shell.RuntimeDiagnostics.NetworkFile + ".tmp",
            Shell.RuntimeDiagnostics.AudioFile,
            Shell.RuntimeDiagnostics.AudioFile + ".tmp",
            "window-background.png",
            "window-background.png.tmp",
            "elitesip.log",
            "crash.log",
            ClientEventLog.FileName,
            ClientEventLog.FileName + ".tmp",
            ClientEventLog.FileName + ".session",
        })
        {
            try
            {
                File.Delete(Path.Combine(directory, name));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(name);
            }
        }

        // Только известный каталог recovery; junction/symlink не обходится.
        var recovery = Path.Combine(directory, "history.db.recovery");
        try
        {
            if (Directory.Exists(recovery))
            {
                if ((File.GetAttributes(recovery) & FileAttributes.ReparsePoint) != 0)
                {
                    failures.Add("history.db.recovery (reparse point)");
                }
                else
                {
                    foreach (var file in Directory.GetFiles(recovery))
                    {
                        try { File.Delete(file); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            failures.Add("history.db.recovery/" + Path.GetFileName(file));
                        }
                    }
                    Directory.Delete(recovery, recursive: false);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            failures.Add("history.db.recovery");
        }

        // Ротированные файлы журнала: elitesip-<время>.log.
        try
        {
            foreach (var rotated in Directory.GetFiles(directory, "elitesip-*.log")
                .Concat(Directory.GetFiles(directory, "support-*.zip")))
            {
                try
                {
                    File.Delete(rotated);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    failures.Add(Path.GetFileName(rotated));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            failures.Add("elitesip-*.log");
        }

        if (failures.Count == 0)
        {
            try { File.Delete(Path.Combine(directory, AppSettings.ResetMarkerName)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(AppSettings.ResetMarkerName);
            }
        }

        return failures;
    }
}
