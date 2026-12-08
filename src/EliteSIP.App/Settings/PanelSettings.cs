using System.Text.Json.Serialization;
using EliteSIP.AdminAccess;
using EliteSIP.App.Panel;

namespace EliteSIP.App.Settings;

/// <summary>Режим машины: слушать панель или жить своим умом.</summary>
///
/// <remarks>
/// Действует на машину целиком, а не на отдельные настройки: половинчатый режим
/// означал бы, что администратор не может ответить на вопрос «управляется ли
/// это рабочее место», не перебрав два десятка полей.
/// </remarks>
public enum PanelMode
{
    /// <summary>
    /// Файл предустановок не применяется ни в чём. Это же — состояние машины,
    /// которую поднимали не ключом.
    /// </summary>
    Manual,

    /// <summary>
    /// Файл предустановок применяется. Управляемые поля показываются, но не
    /// редактируются локально.
    /// </summary>
    Managed,
}

/// <summary>Что машина знает о панели: чем она для неё опознаётся и чем ходит.</summary>
public sealed class PanelSettings : Observable
{
    public EliteSIP.PanelLink.SleepPolicy? SleepPolicy { get; set; }
    public string? WorkplaceAudioBackend { get; set; }
    public string? PresetAudioBackend { get; set; }
    public string? WorkplaceWallpaper { get; set; }
    public string? PresetWallpaper { get; set; }

    internal string? EffectiveAudioBackend => Mode == PanelMode.Managed
        ? WorkplaceAudioBackend ?? PresetAudioBackend : null;

    public string? WorkplaceAudioAssignmentId { get; set; }
    public string? LastAudioAssignment { get; set; }

    private string? _audioBackend;
    public string? AudioBackend
    {
        get => _audioBackend;
        set
        {
            if (_audioBackend != value)
            {
                Set(ref _audioBackend, value);
                NotifyChanged(nameof(SelectedAudioBackend));
            }
        }
    }

    [JsonIgnore]
    public string SelectedAudioBackend => EliteSIP.PanelLink.DesktopPolicy.ValidBackend(AudioBackend) ?? "wasapi";

    internal bool ApplyAudioAssignment()
    {
        if (Mode != PanelMode.Managed) { return false; }
        string? backend = EliteSIP.PanelLink.DesktopPolicy.ValidBackend(EffectiveAudioBackend);
        string? assignment = backend is null ? null : WorkplaceAudioBackend is not null
            ? $"workplace:{backend}:{WorkplaceAudioAssignmentId}"
            : $"preset:{PresetID}:{backend}";
        if (assignment == LastAudioAssignment) { return false; }
        if (assignment is null && AppliedRevision == 0) { return false; }

        LastAudioAssignment = assignment;
        if (backend is not null && backend != SelectedAudioBackend)
        {
            AudioBackend = backend;
            return true;
        }

        NotifyChanged(nameof(LastAudioAssignment));
        return false;
    }

    /// <summary>Отрисовка, назначенная этому рабочему месту в Spark.</summary>
    public string? WorkplaceRendering { get; set; }
    public string? WorkplaceRenderingAssignmentId { get; set; }
    public string? LastRenderingAssignment { get; set; }

    private string? _rendering;

    /// <summary>Выбор на машине: <c>auto</c>, <c>hardware</c> или <c>software</c>.</summary>
    public string? Rendering
    {
        get => _rendering;
        set
        {
            if (_rendering != value)
            {
                Set(ref _rendering, value);
                NotifyChanged(nameof(SelectedRendering));
            }
        }
    }

    [JsonIgnore]
    public string SelectedRendering => EliteSIP.PanelLink.DesktopPolicy.ValidRendering(Rendering) ?? "auto";

    /// <summary>Переносит назначение Spark в выбор машины — один раз на назначение.</summary>
    ///
    /// <remarks>
    /// Местная правка после назначения остаётся в силе, пока Spark не выдаст
    /// новое назначение: тогда оно снова перекрывает её.
    /// </remarks>
    internal bool ApplyRenderingAssignment()
    {
        if (Mode != PanelMode.Managed) { return false; }
        var rendering = EliteSIP.PanelLink.DesktopPolicy.ValidRendering(WorkplaceRendering);
        var assignment = rendering is null ? null : $"workplace:{rendering}:{WorkplaceRenderingAssignmentId}";
        if (assignment == LastRenderingAssignment) { return false; }

        LastRenderingAssignment = assignment;
        if (rendering is not null && rendering != SelectedRendering)
        {
            Rendering = rendering;
            return true;
        }

        NotifyChanged(nameof(LastRenderingAssignment));
        return false;
    }

    internal string? EffectiveWallpaper => Mode == PanelMode.Managed
        ? WorkplaceWallpaper ?? PresetWallpaper : null;

    public bool AutoHoldOnAudioFailure { get; set; }

    private string _pendingWorkFormat = string.Empty;
    public string PendingWorkFormat
    {
        get => _pendingWorkFormat;
        set => Set(ref _pendingWorkFormat, value);
    }
    private string _installationID = string.Empty;
    private string? _recoverySubmittedInstallationID;

    public string? RecoverySubmittedInstallationID
    {
        get => _recoverySubmittedInstallationID;
        set => Set(ref _recoverySubmittedInstallationID, value);
    }

    private DateTimeOffset? _recoverySubmittedAt;

    public DateTimeOffset? RecoverySubmittedAt
    {
        get => _recoverySubmittedAt;
        set => Set(ref _recoverySubmittedAt, value);
    }
    private string? _protectedChannelKey;
    private string _presetID = string.Empty;
    private string _presetName = string.Empty;
    private int _appliedRevision;
    private DateTimeOffset? _appliedAt;
    private DateTimeOffset? _lastContactAt;
    private PanelMode _mode = PanelMode.Manual;
    private bool _wantsResync;
    private string? _protectedMachineKey;
    private int _appliedConfigRevision;
    private int _appliedQueuesRevision;
    private int _appliedCallFilterRevision;
    private string _sentSupportRequest = string.Empty;
    private string _appliedConfigFingerprint = string.Empty;
    private bool _machineKeyRegistered;
    private Guid? _mainProfileId;
    private string _lastNumberNotice = string.Empty;
    private string _lockedWorkFormat = string.Empty;

    /// <summary>
    /// Единственное, по чему панель вообще узнаёт эту машину.
    /// </summary>
    ///
    /// <remarks>
    /// Приезжает в пакете активации и сообщается при каждом запросе за файлом
    /// предустановок. <b>Не теряется при сбросе учётки</b>: учётка — это
    /// телефон, а идентификатор — это машина.
    /// </remarks>
    public string InstallationID
    {
        get => _installationID;
        set
        {
            Set(ref _installationID, value);
            NotifyChanged(nameof(IsActivated));
            NotifyChanged(nameof(HasChannelKey));
            NotifyChanged(nameof(IsManaged));
        }
    }

    /// <summary>
    /// Помашинный ключ доступа к каналу раздачи, зашифрованный DPAPI.
    /// </summary>
    ///
    /// <remarks>
    /// Приезжает в пакете активации. Им машина берёт файл предустановок, свой
    /// административный пароль и проверяет отзыв; общая пара из установщика
    /// открывает теперь только выпуски.
    ///
    /// <b>Панель убирает его на своей стороне — и машина перестаёт получать что
    /// бы то ни было.</b> Это и есть отзыв доступа.
    ///
    /// Под DPAPI по тому же сквозному правилу, что и пароль SIP: на macOS он
    /// лежал в файле с правами <c>0600</c>, а на Windows права такой защиты не
    /// дают. Унесённый файл настроек ключа канала не отдаёт.
    /// </remarks>
    public string? ProtectedChannelKey
    {
        get => _protectedChannelKey;
        set
        {
            Set(ref _protectedChannelKey, value);
            NotifyChanged(nameof(HasChannelKey));
        }
    }

    /// <summary>
    /// Предустановка, под которой машина живёт.
    /// </summary>
    ///
    /// <remarks>
    /// Ищет она себя в файле по идентификатору, а <b>не по имени</b>: имя
    /// переименовывают, и поиск по нему разорвал бы связь у всех машин разом.
    /// Имя хранится рядом только затем, чтобы было что показать человеку.
    /// </remarks>
    public string PresetID
    {
        get => _presetID;
        set
        {
            Set(ref _presetID, value);
            NotifyChanged(nameof(IsManaged));
        }
    }

    public string PresetName
    {
        get => _presetName;
        set => Set(ref _presetName, value);
    }

    /// <summary>Применённая ревизия. Ноль означает «ни одной ещё не применяли».</summary>
    public int AppliedRevision
    {
        get => _appliedRevision;
        set => Set(ref _appliedRevision, value);
    }

    public DateTimeOffset? AppliedAt
    {
        get => _appliedAt;
        set => Set(ref _appliedAt, value);
    }

    /// <summary>
    /// Когда канал последний раз ответил.
    /// </summary>
    ///
    /// <remarks>
    /// Не то же, что <see cref="AppliedAt"/>: файл предустановок меняется раз в
    /// месяцы, а спрашивают его раз в два часа. Без этой отметки администратор
    /// узнавал бы о лежащем канале только тогда, когда правка не доехала.
    /// </remarks>
    public DateTimeOffset? LastContactAt
    {
        get => _lastContactAt;
        set => Set(ref _lastContactAt, value);
    }

    public PanelMode Mode
    {
        get => _mode;
        set
        {
            Set(ref _mode, value);
            NotifyChanged(nameof(IsManaged));
            NotifyChanged(nameof(IsWorkFormatLocked));
            NotifyChanged(nameof(LockedSite));
        }
    }

    /// <summary>
    /// Формат работы, закреплённый Spark: <c>office</c> или <c>remote</c>. Пусто —
    /// менеджер выбирает сам.
    /// </summary>
    ///
    /// <remarks>
    /// Хранится сам формат, а не признак «запрещено»: возврат в онлайн обязан
    /// вернуть площадку туда, куда её поставил Spark, даже если конфигурация в
    /// этот раз не дойдёт.
    ///
    /// Действует только под панелью (<see cref="IsWorkFormatLocked"/>): в
    /// оффлайне машиной управляет человек на месте, и запрет теряет смысл вместе
    /// с остальными управляемыми полями. Как на macOS с 0.1.67.
    /// </remarks>
    public string LockedWorkFormat
    {
        get => _lockedWorkFormat;
        set
        {
            Set(ref _lockedWorkFormat, value ?? string.Empty);
            NotifyChanged(nameof(IsWorkFormatLocked));
            NotifyChanged(nameof(LockedSite));
        }
    }

    /// <summary>
    /// Запрещена ли смена формата работы прямо сейчас — без учёта открытого
    /// пароля настроек, который запрет снимает.
    /// </summary>
    [JsonIgnore]
    public bool IsWorkFormatLocked => Mode == PanelMode.Managed && LockedSite is not null;

    /// <summary>Площадка, закреплённая Spark, — если закреплена и машина под панелью.</summary>
    [JsonIgnore]
    public WorkplaceSite? LockedSite => Mode != PanelMode.Managed ? null : SiteOf(_lockedWorkFormat);

    /// <summary>
    /// Формат работы из Spark — площадка. Неизвестное значение — <c>null</c>:
    /// площадку не трогать и не закреплять.
    /// </summary>
    public static WorkplaceSite? SiteOf(string workFormat) => workFormat switch
    {
        "office" => WorkplaceSite.Office,
        "remote" => WorkplaceSite.Remote,
        _ => null,
    };

    /// <summary>
    /// Машина просит применить предустановку заново, даже если ревизия та же
    /// самая.
    /// </summary>
    ///
    /// <remarks>
    /// Нужен потому, что обычное правило линии — «применяем только то, что новее
    /// применённого», — и оно верно ровно до того момента, когда машину
    /// возвращают под предустановку после жизни своим умом. Ревизия за это время
    /// не менялась, локальные правки накопились, и без этого признака возврат не
    /// возвращал <b>ничего</b>: кнопка обещала заменить правки серверными, а
    /// проверка отвечала «настройки уже свежие».
    ///
    /// Живёт в настройках, а не в памяти: возврат нажимают в «Управлении», а
    /// применяется он следующим заходом на канал — между ними умещается и
    /// «Сохранить», и перезапуск, и разговор.
    ///
    /// Снимается тем, кто применил, — и только им.
    /// </remarks>
    public bool WantsResync
    {
        get => _wantsResync;
        set => Set(ref _wantsResync, value);
    }

    /// <summary>Слушает ли машина панель.</summary>
    ///
    /// <remarks>
    /// Отсюда выводится «управляется сервером» у защиты приёма вызова, и
    /// <b>только отсюда</b>: полем из файла он не приезжает, потому что это был
    /// бы второй источник одного факта.
    /// </remarks>
    [JsonIgnore]
    public bool IsManaged => Mode == PanelMode.Managed && PresetID.Length > 0;

    /// <summary>Знает ли панель об этой машине вообще.</summary>
    [JsonIgnore]
    public bool IsActivated => InstallationID.Length > 0;

    /// <summary>
    /// Есть ли чем ходить на канал за своим.
    /// </summary>
    ///
    /// <remarks>
    /// Отдельно от <see cref="IsActivated"/>: машина, поднятая ключом старого
    /// образца, панель знает, а ключа канала у неё нет — и ходить ей нечем, пока
    /// не перепрошьют.
    /// </remarks>
    [JsonIgnore]
    public bool HasChannelKey => IsActivated && !string.IsNullOrEmpty(_protectedChannelKey);

    /// <summary>Кладёт ключ канала под DPAPI. Пустой — стирает.</summary>
    public void SetChannelKey(string key)
        => ProtectedChannelKey = string.IsNullOrEmpty(key) ? null : ProtectedSecret.Protect(key);

    /// <summary>Достаёт ключ канала. <c>null</c> — расшифровать не удалось.</summary>
    ///
    /// <remarks>
    /// Не удалось — это законный исход: файл настроек, принесённый с чужой
    /// машины, расшифровке не поддаётся по построению. Линия панели тогда просто
    /// молчит, и машина живёт тем, что применила раньше, — ровно как при
    /// лежащем канале.
    /// </remarks>
    public string? ChannelKey()
        => _protectedChannelKey is null ? null : ProtectedSecret.Unprotect(_protectedChannelKey);

    /// <summary>
    /// Закрытый ключ машины X25519 под DPAPI (base64 внутри).
    /// </summary>
    ///
    /// <remarks>
    /// Им машина открывает свою конфигурацию из Spark. Создаётся в мастере до
    /// привязки (или при регистрации машины, поднятой ключом активации), живёт
    /// до сброса. <c>null</c> у машины, поднятой ключом и ещё не
    /// зарегистрировавшей свой ключ: ей Spark отдаёт только <c>access/</c>
    /// старого образца.
    /// </remarks>
    public string? ProtectedMachineKey
    {
        get => _protectedMachineKey;
        set
        {
            Set(ref _protectedMachineKey, value);
            NotifyChanged(nameof(HasMachineKey));
        }
    }

    /// <summary>
    /// На какой запрос Spark архив для техподдержки уже отправлен: тот же
    /// запрос лежит на канале, пока Spark не заберёт архив, и без отметки
    /// машина слала бы его каждые пятнадцать минут.
    /// </summary>
    public string SentSupportRequest
    {
        get => _sentSupportRequest;
        set => Set(ref _sentSupportRequest, value);
    }

    /// <summary>
    /// Ревизия применённых подписей раздач. Своя, отдельно от предустановки:
    /// правка подписи предустановку не переприменяет. Ноль — не применялись.
    /// </summary>
    public int AppliedQueuesRevision
    {
        get => _appliedQueuesRevision;
        set => Set(ref _appliedQueuesRevision, value);
    }

    /// <summary>Ревизия применённого общего фильтра. Ноль — не применялся.</summary>
    public int AppliedCallFilterRevision
    {
        get => _appliedCallFilterRevision;
        set => Set(ref _appliedCallFilterRevision, value);
    }

    /// <summary>Ревизия применённой конфигурации — заголовок <c>X-EliteSIP-Config</c>.</summary>
    ///
    /// <remarks>
    /// По нему Spark показывает в карточке сотрудника «Работает»: правка дошла.
    /// Ноль — ещё не применялась; так же обнуляется возвратом в онлайн, чтобы та
    /// же ревизия легла заново поверх местных правок.
    /// </remarks>
    public int AppliedConfigRevision
    {
        get => _appliedConfigRevision;
        set => Set(ref _appliedConfigRevision, value);
    }

    /// <summary>
    /// Отпечаток применённой конфигурации — чтобы заметить правку, вышедшую с
    /// той же ревизией. Пусто — записан до 0.1.65.
    /// </summary>
    public string AppliedConfigFingerprint
    {
        get => _appliedConfigFingerprint;
        set => Set(ref _appliedConfigFingerprint, value ?? string.Empty);
    }

    /// <summary>
    /// Номер, о смене которого панель уже сказала: «Администратор сменил номер:
    /// 205». Пусто — сказать нечего.
    /// </summary>
    public string LastNumberNotice
    {
        get => _lastNumberNotice;
        set => Set(ref _lastNumberNotice, value);
    }

    /// <summary>
    /// Профиль основного номера сотрудника — тот, что был у машины всегда: на нём
    /// её история звонков. Запоминается при первой конфигурации.
    /// </summary>
    public Guid? MainProfileId
    {
        get => _mainProfileId;
        set => Set(ref _mainProfileId, value);
    }

    /// <summary>
    /// Spark знает открытый ключ этой машины: привязана по коду или машина,
    /// поднятая ключом активации, уже зарегистрировала свой.
    /// </summary>
    public bool MachineKeyRegistered
    {
        get => _machineKeyRegistered;
        set => Set(ref _machineKeyRegistered, value);
    }

    [JsonIgnore]
    public bool HasMachineKey => !string.IsNullOrEmpty(_protectedMachineKey);

    /// <summary>
    /// Машина в оффлайне: связь со Spark есть чем вернуть, но она выключена.
    /// </summary>
    ///
    /// <remarks>
    /// Уходит в оффлайн машина, на которой в «Управлении» сохранили правки: с
    /// этой минуты Spark её настроек не трогает — ни конфигурацией, ни
    /// предустановкой. Ключ канала и привязка при этом остаются, поэтому вернуть
    /// её можно кнопкой «Вернуться в онлайн», без новой привязки. Отзыв
    /// работает и в оффлайне: отвязанная в Spark машина сбрасывается всё равно.
    /// </remarks>
    [JsonIgnore]
    public bool IsOffline => Mode == PanelMode.Manual && HasChannelKey;

    /// <summary>Сохраняет ключ машины под DPAPI.</summary>
    public void SetMachineKey(string privateKeyBase64)
        => ProtectedMachineKey = string.IsNullOrEmpty(privateKeyBase64)
            ? null
            : ProtectedSecret.Protect(privateKeyBase64);

    /// <summary>Ключ машины. <c>null</c> — нет или не расшифровался.</summary>
    public string? MachineKey()
        => _protectedMachineKey is null ? null : ProtectedSecret.Unprotect(_protectedMachineKey);
}
