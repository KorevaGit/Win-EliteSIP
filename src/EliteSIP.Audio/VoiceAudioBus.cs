namespace EliteSIP.Audio;

/// <summary>
/// Один аудиотракт на приложение, который берут по очереди.
///
/// <b>Зачем.</b> Микрофон, выход и обработка голоса у оператора одни, а
/// разговоров до трёх, и активная аудиолиния всегда одна. Раньше это выражалось
/// объектом тракта на каждый звонок: фоновые линии держали свои остановленные
/// движки, активная — работающий.
///
/// <b>Почему это не перенос причины, а перенос решения.</b> На macOS общий
/// тракт появился после падения: разбор <c>AVAudioEngine</c> приходился ровно
/// на виток отбоя и накладывался на отложенный блок приватной очереди
/// CoreAudio. Этой причины на Windows нет — приватных очередей AVFAudio здесь
/// не существует. Но само решение остаётся верным по другой, своей причине, и
/// она записана в замерах W0: <b>открытие потока захвата переводит
/// Bluetooth-гарнитуру в режим связи</b> — моно 8 кГц и приглушённый звук во
/// всей системе. Тракт, который собирается и разбирается на каждый звонок,
/// щёлкает этим режимом на каждом звонке, и слышит это не только оператор, а
/// вся система.
///
/// <b>Арбитраж маршрута не переносится.</b> В оригинале шина умела просить
/// систему отдать ей ближайшую беспроводную гарнитуру
/// (<c>AVAudioRoutingArbiter</c>) — так FaceTime забирает AirPods у соседнего
/// iPhone. В Windows такого понятия нет вовсе: гарнитура принадлежит той
/// машине, с которой сопряжена, и договариваться не с кем и не о чем. Здесь от
/// этого остаётся ровно ничего — не заглушка, а отсутствие: подпирать
/// несуществующее API пустым методом значит однажды дать кому-то повод его
/// «починить».
///
/// <b>Замок один, а не два.</b> В оригинале порядок операций держала
/// последовательная очередь, а ключ владельца жил под отдельным
/// <c>os_unfair_lock</c>, потому что захват занимает до восьми десятых секунды
/// на открытии устройства, а спин-замок столько держать нельзя. Здесь замок
/// обычный и сериализует управление устройством. Для интерфейса публикуется
/// отдельный неизменяемый снимок владельца: чтение шкал не ждёт драйвер.
/// </summary>
public sealed class VoiceAudioBus : IDisposable
{
    /// <summary>
    /// Через сколько отдавать устройство после того, как тракт освободили.
    ///
    /// Секунда — это компромисс из оригинала, и он не про скорость. Меньше —
    /// устройство пересобирается между двумя быстрыми звонками, и оператор
    /// платит паузой в начале второго. Больше — гарнитура заметно дольше висит
    /// в режиме связи, а на Windows это значит приглушённый звук во всей
    /// системе.
    /// </summary>
    public static readonly TimeSpan DefaultRetirementDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Сколько ждать подъёма тракта, прежде чем признать устройство зависшим.
    /// </summary>
    ///
    /// <remarks>
    /// Обычный подъём — до 0,8 с, на Bluetooth до секунды. 1 декабря 2026 на
    /// EEJ9SOD открытие гарнитуры не вернулось почти шесть минут, и всё это
    /// время каждый следующий звонок ждал его же замка: десять звонков подряд
    /// без звука. Зависший запуск остаётся на своём потоке, тракт заменяется
    /// свежим, а пока зависший не вернулся, новые подъёмы отказывают сразу —
    /// открывать то же устройство значило бы завесить ещё один поток.
    /// </remarks>
    public static readonly TimeSpan DefaultStartDeadline = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly Func<VoiceAudioConfiguration, IVoiceAudioEngine> _factory;
    private readonly DelayedWorkScheduler _schedule;
    private readonly TimeSpan _retirementDelay;
    private readonly TimeSpan _startDeadline;
    private sealed record AbandonedStart(string? Input, string? Output, Task Cleanup);
    private AbandonedStart[] _abandonedStarts = [];
    private readonly AudioOwnership _ownership = new();

    private IVoiceAudioEngine _current;
    private IDisposable? _retirement;
    private VoiceAudioConfiguration? _lastConfiguration;
    private bool _disposed;
    private sealed record PublishedOwner(AudioOwnerToken Token, IVoiceAudioEngine Engine);
    private PublishedOwner? _published;

    /// <param name="engine">Тракт, с которого начинаем.</param>
    /// <param name="factory">Чем собирать сменный после освобождения устройства.</param>
    /// <param name="scheduler">Чем откладывать освобождение. По умолчанию — таймер.</param>
    /// <param name="retirementDelay">Отсрочка освобождения.</param>
    public VoiceAudioBus(
        IVoiceAudioEngine engine,
        Func<VoiceAudioConfiguration, IVoiceAudioEngine> factory,
        DelayedWorkScheduler? scheduler = null,
        TimeSpan? retirementDelay = null,
        TimeSpan? startDeadline = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(factory);

        _current = engine;
        _factory = factory;
        _schedule = scheduler ?? ScheduleOnTimer;
        _retirementDelay = retirementDelay ?? DefaultRetirementDelay;
        _startDeadline = startDeadline ?? DefaultStartDeadline;
    }

    /// <summary>Держит ли тракт хоть кто-нибудь.</summary>
    public bool IsBusy
    {
        get
        {
            return Volatile.Read(ref _published) is not null;
        }
    }

    /// <summary>
    /// Наш ли звук сейчас.
    ///
    /// Нужен фоновым линиям: своего тракта у них больше нет, и это единственный
    /// способ не тронуть чужой.
    /// </summary>
    public bool IsOwner(AudioOwnerToken token)
    {
        return !token.IsNone && Volatile.Read(ref _published)?.Token == token;
    }

    /// <summary>
    /// Забирает тракт себе и запускает его.
    ///
    /// Прежний владелец отпускается здесь же и до запуска, а не оставляется на
    /// совесть вызывающего. Порядок обязателен: два запущенных тракта на одном
    /// устройстве делят его между собой, а Bluetooth-гарнитуру держат в режиме
    /// связи всё время, пока жив хоть один.
    /// </summary>
    public void Claim(
        AudioOwnerToken token,
        VoiceAudioConfiguration configuration,
        VoiceAudioHandlers handlers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(handlers);
        if (token.IsNone) { throw new ArgumentException("пустой ключ не может владеть трактом", nameof(token)); }

        using var trace = new AudioOperationTrace(handlers.Diagnostic, $"Claim {token}", "ожидание шины");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            // Освобождение устройства отменяется: оно снова нужно. Заодно это
            // быстрый путь для звонка сразу после отбоя — устройство не успело
            // закрыться.
            CancelRetirement();
            _lastConfiguration = configuration;

            // До остановки прежнего, а не в запуске: зависший движок держит
            // свой замок, и даже его остановка ждала бы Windows.
            // Другие устройства — можно: так звонок уходит на запасной звук,
            // пока зависшая гарнитура не вернулась.
            if (HasConflictingStart(configuration))
            {
                throw new VoiceAudioException("гарнитура не отвечает в Windows: прежнее открытие ещё не вернулось");
            }

            IVoiceAudioEngine engine = _current;

            // Владение снимается до перестройки, а не после успешного запуска:
            // пока тракт перестраивается, звук не идёт ни у кого, и считать его
            // своим не должна ни прежняя линия, ни новая.
            _ownership.ReleaseAny();
            // Устройство уже занято запуском, но ещё не принадлежит линии.
            Volatile.Write(ref _published, new PublishedOwner(default, engine));

            try
            {
                trace.Stage = "остановка предыдущего тракта";
                engine.Stop();
                trace.Stage = "настройка тракта";
                engine.Reconfigure(configuration);
                engine.Handlers = handlers;
                cancellationToken.ThrowIfCancellationRequested();
                trace.Stage = "запуск с таймаутом";
                StartWithDeadline(engine, configuration);
                if (cancellationToken.IsCancellationRequested)
                {
                    engine.Handlers = VoiceAudioHandlers.None;
                    engine.Stop();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                _ownership.Take(token);
                Volatile.Write(ref _published, new PublishedOwner(token, engine));
            }
            catch
            {
                // Тракт не поднялся — владельцем никто не становится, иначе
                // линия считала бы своим звук, которого нет, и не отдала бы его
                // следующей.
                Volatile.Write(ref _published, null);
                _ownership.ReleaseAny();
                engine.Handlers = VoiceAudioHandlers.None;
                throw;
            }
        }
    }

    /// <summary>
    /// Отпускает тракт, если он всё ещё за этим владельцем.
    ///
    /// Чужой ключ — тихий отказ, а не ошибка: сюда приходят и по отбою, и от
    /// запоздавшей финализации снятой сессии, и второй раз подряд. Единственное,
    /// чего делать нельзя, — заглушить разговор, который сейчас идёт на другой
    /// линии.
    /// </summary>
    public bool Release(AudioOwnerToken token)
    {
        lock (_gate)
        {
            if (_disposed || !_ownership.Release(token))
            {
                return false;
            }

            Volatile.Write(ref _published, null);
            _current.Stop();
            _current.Handlers = VoiceAudioHandlers.None;
            ScheduleRetirement();
            return true;
        }
    }

    /// <summary>
    /// Даёт добраться до тракта тому, кто им владеет.
    ///
    /// Возврат <c>false</c> означает «звук сейчас не ваш» — для фоновой линии
    /// это обычное состояние, а не отказ.
    /// </summary>
    public bool WithEngine(AudioOwnerToken token, Action<IVoiceAudioEngine> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return TryWithEngine<object?>(token, engine => { body(engine); return null; }, out _);
    }

    /// <summary>То же, но с ответом: уровни, счётчики, состояние.</summary>
    public bool TryWithEngine<TResult>(
        AudioOwnerToken token,
        Func<IVoiceAudioEngine, TResult> body,
        out TResult result)
    {
        ArgumentNullException.ThrowIfNull(body);

        lock (_gate)
        {
            if (_disposed || !_ownership.IsOwner(token))
            {
                result = default!;
                return false;
            }

            // Действие управления и проверка токена — одна операция. Иначе
            // запоздавший Apply прежнего владельца мог изменить новый звонок.
            result = body(_current);
            return true;
        }
    }

    /// <summary>Diagnostic reads must never wait for a driver operation holding the bus.</summary>
    public bool TryInspectEngine<TResult>(AudioOwnerToken token,
        Func<IVoiceAudioEngine, TResult> read, out TResult result)
    {
        ArgumentNullException.ThrowIfNull(read);
        result = default!;
        if (!Monitor.TryEnter(_gate)) { return false; }
        try
        {
            if (_disposed || !_ownership.IsOwner(token)) { return false; }
            result = read(_current);
            return true;
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>
    /// Применяет настройки к тракту на ходу — если он за этим владельцем.
    ///
    /// Запоминаются настройки и для сменного тракта: освобождённое устройство
    /// собирается заново по последним настройкам, и без этого следующий
    /// звонок встал бы на прежние.
    /// </summary>
    public bool Apply(AudioOwnerToken token, VoiceAudioConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        lock (_gate)
        {
            if (_disposed || !_ownership.IsOwner(token))
            {
                return false;
            }

            _lastConfiguration = configuration;
        }

        return WithEngine(token, engine => engine.Apply(configuration));
    }

    /// <summary>Открывает новый маршрут до отключения рабочего запасного звука.</summary>
    public bool TrySwitchRoute(AudioOwnerToken token, VoiceAudioConfiguration configuration, VoiceAudioHandlers handlers)
    {
        lock (_gate)
        {
            if (_disposed || !_ownership.IsOwner(token) || IsDeviceHung) { return false; }

            var candidate = _factory(configuration);
            try
            {
                candidate.Handlers = VoiceAudioHandlers.None;
                StartWithDeadline(candidate, configuration);
            }
            catch
            {
                // По таймауту StartWithDeadline сам освободит движок после выхода из драйвера.
                if (!IsDeviceHung) { _ = Task.Run(candidate.Dispose); }
                throw;
            }

            var previous = _current;
            previous.Handlers = VoiceAudioHandlers.None;
            _current = candidate;
            _lastConfiguration = configuration;
            candidate.Handlers = handlers;
            Volatile.Write(ref _published, new PublishedOwner(token, candidate));
            _ = Task.Run(previous.Dispose);
            return true;
        }
    }

    /// <summary>
    /// Уровни тракта для шкал — у того, кто им сейчас владеет. <c>null</c> —
    /// тракт свободен, и шкалам показывать нечего.
    /// </summary>
    ///
    /// <remarks>
    /// Без токена, в отличие от прочего: шкалы окна настроек не владеют ни
    /// одной линией, а спросить «как слышно разговор» им нужно. Читать уровни
    /// безопасно кому угодно — управлять трактом по-прежнему может только
    /// владелец.
    /// </remarks>
    public AudioLevels? TakeLevels()
    {
        var owner = Volatile.Read(ref _published);
        if (owner is null || owner.Token.IsNone) { return null; }
        var levels = owner.Engine.TakeLevels();
        return ReferenceEquals(owner, Volatile.Read(ref _published)) ? levels : null;
    }

    /// <summary>Пересобирает тракт по требованию владельца.</summary>
    public bool Restart(AudioOwnerToken token, string reason) =>
        WithEngine(token, engine => engine.Restart(reason));

    public void Dispose()
    {
        IVoiceAudioEngine engine;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ownership.ReleaseAny();
            Volatile.Write(ref _published, null);
            CancelRetirement();
            engine = _current;
        }

        engine.Stop();
        engine.Dispose();
    }

    /// <summary>
    /// Ставит устройство на освобождение. Вызывается под замком.
    ///
    /// <b>Зачем освобождать то, ради чего всё затевалось.</b> Общий тракт
    /// появился, чтобы устройство не пересобиралось на каждом звонке, — и это
    /// по-прежнему так. Но замеры W0 говорят, что Bluetooth-гарнитуру
    /// возвращает из режима связи только закрытие потока захвата, а не его
    /// остановка. Значит вопрос не в том, освобождать ли, а <b>когда</b>: не в
    /// витке отбоя, где оператор ждёт, и не сразу, потому что следующий звонок
    /// может начаться через секунду.
    ///
    /// Звонок, начатый раньше срока, освобождение отменяет.
    /// </summary>
    /// <summary>Устройство зависло: прежний подъём ещё не вернулся из Windows.</summary>
    public bool IsDeviceHung =>
        Volatile.Read(ref _abandonedStarts).Any(start => !start.Cleanup.IsCompleted);

    private bool HasConflictingStart(VoiceAudioConfiguration configuration) =>
        Volatile.Read(ref _abandonedStarts).Any(start => !start.Cleanup.IsCompleted
            && (string.Equals(start.Input, configuration.InputDeviceId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(start.Output, configuration.OutputDeviceId, StringComparison.OrdinalIgnoreCase)));

    private void StartWithDeadline(IVoiceAudioEngine engine, VoiceAudioConfiguration configuration)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                engine.Start();
                started.TrySetResult();
            }
#pragma warning disable CA1031 // исключение уходит ждущему целиком, как при обычном вызове
            catch (Exception error)
            {
                started.TrySetException(error);
            }
#pragma warning restore CA1031
        })
        {
            IsBackground = true,
            Name = "elitesip-audio-start",
        };
        thread.Start();

        if (((IAsyncResult)started.Task).AsyncWaitHandle.WaitOne(_startDeadline))
        {
            started.Task.GetAwaiter().GetResult();
            return;
        }

        // Зависший движок больше не наш: из общего состояния он вынут, и
        // когда Windows всё-таки вернёт вызов, его разберут там же.
        engine.Handlers = VoiceAudioHandlers.None;
        Task cleanup = started.Task.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
                RetireAbandoned(engine, configuration);
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
        Volatile.Write(ref _abandonedStarts,
            [.. _abandonedStarts.Where(start => !start.Cleanup.IsCompleted),
                new AbandonedStart(configuration.InputDeviceId, configuration.OutputDeviceId, cleanup)]);
        ReplaceAbandoned(engine, configuration);

        throw new VoiceAudioException(
            $"гарнитура не ответила за {_startDeadline.TotalSeconds:0} с — устройство зависло в Windows");
    }

    /// <summary>Под замком: зависший заменяется свежим, если тот собирается.</summary>
    private void ReplaceAbandoned(IVoiceAudioEngine abandoned, VoiceAudioConfiguration configuration)
    {
        if (!ReferenceEquals(_current, abandoned)) { return; }
        try
        {
            _current = _factory(configuration);
        }
#pragma warning disable CA1031 // не собрался — заменим, когда зависший вернётся
        catch
        {
        }
#pragma warning restore CA1031
    }

    private void RetireAbandoned(IVoiceAudioEngine abandoned, VoiceAudioConfiguration configuration)
    {
        try
        {
            abandoned.Stop();
            abandoned.Dispose();
        }
#pragma warning disable CA1031 // разбор брошенного движка не должен ронять процесс
        catch
        {
        }
#pragma warning restore CA1031

        lock (_gate)
        {
            if (!_disposed) { ReplaceAbandoned(abandoned, configuration); }
        }
    }

    private void ScheduleRetirement()
    {
        CancelRetirement();
        _retirement = _schedule(_retirementDelay, Retire);
    }

    private void CancelRetirement()
    {
        _retirement?.Dispose();
        _retirement = null;
    }

    /// <summary>Отдаёт устройство системе и заводит сменный тракт.</summary>
    private void Retire()
    {
        IVoiceAudioEngine? previous = null;

        lock (_gate)
        {
            _retirement = null;

            // Отмена не останавливает работу, которая уже началась: и таймер, и
            // очередь оригинала ведут себя одинаково. Поэтому проверка здесь —
            // не перестраховка, а единственное, что отделяет освобождение
            // устройства от разговора, начавшегося миллисекунду назад.
            if (_disposed || _ownership.IsBusy)
            {
                return;
            }

            // Выключенное «отпускать устройство» означает ровно это: тракт
            // живёт дальше и держит устройство. На проводной гарнитуре
            // отпускать нечего, а лишняя пересборка стоит паузы в начале
            // следующего звонка.
            if (_lastConfiguration?.ReleasesDeviceWhenIdle == false)
            {
                return;
            }

            IVoiceAudioEngine replacement;
            try
            {
                replacement = _factory(_lastConfiguration ?? new VoiceAudioConfiguration());
            }
#pragma warning disable CA1031 // намеренно: см. комментарий
            catch
            {
                // Свежий не собрался — оставляем прежний. Разговор без
                // эхоподавления плох, разговор без тракта невозможен вовсе.
                return;
            }
#pragma warning restore CA1031

            previous = _current;
            _current = replacement;
        }

        // Прежний разбирается вне замка: на Windows закрытие потоков WASAPI —
        // это ожидание звуковой службы, и держать на нём захват тракта значило
        // бы добавить эту паузу к началу следующего звонка. Гонки нет: из
        // общего состояния он уже вынут, и достать его больше неоткуда.
        previous.Stop();
        previous.Dispose();
    }

    private static Timer ScheduleOnTimer(TimeSpan delay, Action work)
    {
        // Таймер освобождает себя сам после срабатывания, а до него его
        // освобождает отмена. Двойное освобождение таймера безопасно, и на нём
        // здесь всё и держится: отмена и срабатывание могут прийти
        // одновременно.
        Timer? timer = null;
        timer = new Timer(
            _ =>
            {
                timer!.Dispose();
                work();
            },
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);

        timer.Change(delay, Timeout.InfiniteTimeSpan);
        return timer;
    }
}
