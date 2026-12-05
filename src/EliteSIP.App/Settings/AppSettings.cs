using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using EliteSIP.App.Panel;

// Псевдоним: у раздела оформления есть свойство `Theme`, и оно закрывает собой
// одноимённое пространство имён — тип пришлось бы писать полным путём в каждой
// строке.
using AppearanceMode = EliteSIP.App.Theme.Appearance;

namespace EliteSIP.App.Settings;

/// <summary>Откуда человек работает сегодня.</summary>
///
/// <remarks>
/// Не пометка, а переезд: вместе с местом меняется адрес АТС по паре из
/// настроек, регистрация снимается и поднимается заново.
///
/// Третьего значения «определять самому» здесь нет и не будет: оно означало бы
/// «не выбирать», а выбирает как раз человек — тот же менеджер с тем же номером
/// сидит то в офисе, то дома, и знает об этом только он.
/// </remarks>
public enum WorkplaceSite
{
    Office,
    Remote,
}

/// <summary>Язык интерфейса: как в системе, русский, английский.</summary>
public enum LanguageSetting
{
    System,
    Russian,
    English,
}

/// <summary>Куда играть рингтон.</summary>
public enum RingtoneOutput
{
    /// <summary>Системное устройство: гарнитуру на столе не слышно.</summary>
    SystemDefault,

    /// <summary>То же устройство, что и разговор.</summary>
    CallDevice,
}

/// <summary>Звук: устройства, усиление, громкость.</summary>
public sealed class AudioSettings : Observable
{
    private string? _inputDeviceId;
    private string? _inputDeviceName;
    private string? _outputDeviceId;
    private string? _outputDeviceName;
    private double _microphoneGain = 1.0;
    private double _playbackVolume = 1.0;
    private bool _automaticGainControl;
    private bool _noiseSuppression = true;
    private bool _backgroundVoiceSuppression = true;
    private bool _receiveGainControl;
    private bool _microphoneMuted;
    private bool _releasesDeviceWhenIdle = true;
    private bool _mutesSystemSounds;
    private bool _rejectIncomingDuringAudioRecovery;
    private EliteSIP.Audio.WindowsCaptureProcessing _windowsProcessing = EliteSIP.Audio.WindowsCaptureProcessing.Auto;

    /// <summary>Постоянный идентификатор конечной точки. <c>null</c> — системное.</summary>
    ///
    /// <remarks>
    /// Идентификатор один, а не два, как было на macOS: строка конечной точки
    /// Windows переживает и перезагрузку, и переподключение устройства.
    /// Имя рядом хранится только для человека — опознавать по нему нельзя.
    /// </remarks>
    public string? InputDeviceId
    {
        get => _inputDeviceId;
        set => Set(ref _inputDeviceId, value);
    }

    public string? InputDeviceName
    {
        get => _inputDeviceName;
        set => Set(ref _inputDeviceName, value);
    }

    public string? OutputDeviceId
    {
        get => _outputDeviceId;
        set => Set(ref _outputDeviceId, value);
    }

    public string? OutputDeviceName
    {
        get => _outputDeviceName;
        set => Set(ref _outputDeviceName, value);
    }

    /// <summary>Своя ручка усиления: у половины гарнитур своей нет вовсе.</summary>
    public double MicrophoneGain
    {
        get => _microphoneGain;
        set => Set(ref _microphoneGain, value);
    }

    /// <summary>До 200 %: умножение в тракте, после него мягкий ограничитель (с 2 октября 2026).</summary>
    ///
    /// <remarks>
    /// Ручка, которая двигается и ничего не меняет, хуже её отсутствия.
    /// Системная громкость сюда не годится — она меняет звук всей машины, а
    /// тише надо сделать только собеседника.
    /// </remarks>
    public double PlaybackVolume
    {
        get => _playbackVolume;
        set => Set(ref _playbackVolume, value);
    }

    /// <summary>
    /// Микрофон заглушён кнопкой панели. Хранится, а не живёт только в линиях:
    /// оператор глушит его и до звонка, и заглушённым он остаётся, пока его
    /// не включат, — через звонки, переподключение и перезапуск.
    /// </summary>
    public bool MicrophoneMuted
    {
        get => _microphoneMuted;
        set => Set(ref _microphoneMuted, value);
    }

    /// <summary>Выравнивать громкость собеседника. По умолчанию выключено.</summary>
    public bool ReceiveGainControl
    {
        get => _receiveGainControl;
        set => Set(ref _receiveGainControl, value);
    }

    /// <summary>Единственное, что в обработке голоса действительно спорно.</summary>
    ///
    /// <remarks>
    /// По умолчанию выключена, как в оригинале: на хорошей гарнитуре АРУ
    /// «дышит», а тихий микрофон подтягивается ползунком.
    /// </remarks>
    public bool AutomaticGainControl
    {
        get => _automaticGainControl;
        set
        {
            Set(ref _automaticGainControl, value);
            NotifyChanged(nameof(GainIsAdjustable));
        }
    }

    /// <summary>Можно ли тянуть ручку усиления руками.</summary>
    ///
    /// <remarks>
    /// При включённой автоматике ручка гаснет, и это не придирка к виду: она
    /// отдаёт уровень входа обработчику, тот его тут же переставляет по своему
    /// счёту — и ползунок оказывается регулятором, который двигается и ничего
    /// не меняет. Оператор при этом тянет его вправо, слышит «меня всё так же
    /// плохо слышно» и делает единственный доступный вывод: сломано приложение.
    /// </remarks>
    [JsonIgnore]
    public bool GainIsAdjustable => !_automaticGainControl;

    /// <summary>Шумодав. Выключать — только на гарнитуре: он же добирает эхо.</summary>
    public bool NoiseSuppression
    {
        get => _noiseSuppression;
        set => Set(ref _noiseSuppression, value);
    }

    /// <summary>Приглушать голоса вокруг — то, чего шумодав не делает.</summary>
    ///
    /// <remarks>
    /// Отдельный переключатель, а не часть шумодава: блок решает по уровню, и
    /// у оператора с очень тихой манерой речи или с микрофоном ноутбука он
    /// может задевать его самого. Тогда выключается он один, а шумодав и
    /// эхоподавление остаются.
    /// </remarks>
    public bool BackgroundVoiceSuppression
    {
        get => _backgroundVoiceSuppression;
        set => Set(ref _backgroundVoiceSuppression, value);
    }

    /// <summary>
    /// Молчать ли служебным звукам (клавиши, подключение, отбой). Рингтон играет всегда.
    /// В настройках — выключатель «Тоны клавиш и сигналы разговора» с обратным
    /// смыслом; имя поля общее с Linux, как <c>callSoundsEnabled</c> на macOS.
    /// </summary>
    public bool MutesSystemSounds
    {
        get => _mutesSystemSounds;
        set => Set(ref _mutesSystemSounds, value);
    }

    public bool RejectIncomingDuringAudioRecovery
    {
        get => _rejectIncomingDuringAudioRecovery;
        set => Set(ref _rejectIncomingDuringAudioRecovery, value);
    }

    /// <summary>Отпускать ли устройство между звонками.</summary>
    public bool ReleasesDeviceWhenIdle
    {
        get => _releasesDeviceWhenIdle;
        set => Set(ref _releasesDeviceWhenIdle, value);
    }

    /// <summary>
    /// Обработка Windows на микрофоне. По умолчанию «авто»: на гарнитуре
    /// выключена, на встроенном микрофоне — включена. См.
    /// <see cref="EliteSIP.Audio.WindowsCaptureProcessing"/>.
    /// </summary>
    ///
    /// <remarks>
    /// В старых файлах поля нет — читается умолчание, переносить нечего.
    /// </remarks>
    public EliteSIP.Audio.WindowsCaptureProcessing WindowsProcessing
    {
        get => _windowsProcessing;
        set => Set(ref _windowsProcessing, value);
    }
}

/// <summary>Рингтон: играть ли, как громко, куда и чем.</summary>
///
/// <remarks>
/// Звук на своём рабочем месте человек выбирает сам — потому раздел и
/// менеджерский, а не административный.
/// </remarks>
public sealed class RingtoneSettings : Observable
{
    private bool _isEnabled = true;
    private double _volume = 0.7;
    private RingtoneOutput _output = RingtoneOutput.CallDevice;
    private string? _customSoundPath;

    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    public double Volume
    {
        get => _volume;
        set => Set(ref _volume, value);
    }

    public RingtoneOutput Output
    {
        get => _output;
        set => Set(ref _output, value);
    }

    /// <summary>Свой файл или <c>null</c> — стандартный.</summary>
    public string? CustomSoundPath
    {
        get => _customSoundPath;
        set
        {
            Set(ref _customSoundPath, value);
            NotifyChanged(nameof(HasCustomSound));
            NotifyChanged(nameof(SoundIsMissing));
        }
    }

    [JsonIgnore]
    public bool HasCustomSound => !string.IsNullOrEmpty(_customSoundPath);

    /// <summary>Файл выбран, но его нет на диске.</summary>
    ///
    /// <remarks>
    /// Пропавший файл называется прямо: рингтон в этом случае молча вернётся к
    /// стандартному, и человек должен понимать почему, а не слышать не то.
    /// </remarks>
    [JsonIgnore]
    public bool SoundIsMissing => HasCustomSound && !File.Exists(_customSoundPath);
}

/// <summary>Оформление и язык.</summary>
/// <summary>Где стояла панель в прошлый раз.</summary>
///
/// <remarks>
/// Отдельным разделом, а не полем оформления: это не настройка, а память окна.
/// Пустые значения означают первый запуск — тогда панель встаёт посреди экрана.
/// </remarks>
public sealed class PanelPlacementSettings : Observable
{
    private double? _left;
    private double? _top;

    public double? Left
    {
        get => _left;
        set => Set(ref _left, value);
    }

    public double? Top
    {
        get => _top;
        set => Set(ref _top, value);
    }

    private double? _width;
    private double? _height;

    /// <summary>Ширина, до которой панель растянули. <c>null</c> — исходная.</summary>
    public double? Width
    {
        get => _width;
        set => Set(ref _width, value);
    }

    /// <summary>Высота, до которой панель растянули. <c>null</c> — по содержимому.</summary>
    public double? Height
    {
        get => _height;
        set => Set(ref _height, value);
    }
}

public enum BackgroundTransparency { Off, Light, Medium, Strong }

public sealed class AppearanceSettings : Observable
{
    private AppearanceMode _theme = AppearanceMode.System;
    private LanguageSetting _language = LanguageSetting.System;
    private bool _sparkWallpaperHandled;
    public bool SparkWallpaperHandled
    {
        get => _sparkWallpaperHandled;
        set => Set(ref _sparkWallpaperHandled, value);
    }

    private string _backgroundImagePath = string.Empty;
    private int _backgroundScale = 100;
    private int _backgroundBlur = 8;
    private int _backgroundBrightness = 100;
    private BackgroundTransparency _backgroundTransparency;
    private bool _themeChosenByUser;
    private bool _transparencyChosenByUser;
    private bool _showsPanelVolume = true;

    /// <summary>
    /// Показывать ли на панели ползунки громкости собеседника и микрофона.
    /// Без них панель короче, а микрофон отключается клавишей в ряду клавиш.
    /// </summary>
    public bool ShowsPanelVolume { get => _showsPanelVolume; set => Set(ref _showsPanelVolume, value); }
    public bool ThemeChosenByUser { get => _themeChosenByUser; set => Set(ref _themeChosenByUser, value); }
    public bool TransparencyChosenByUser { get => _transparencyChosenByUser; set => Set(ref _transparencyChosenByUser, value); }

    public string BackgroundImagePath
    {
        get => _backgroundImagePath;
        set
        {
            Set(ref _backgroundImagePath, value ?? string.Empty);
            NotifyChanged(nameof(HasBackgroundImage));
        }
    }

    [JsonIgnore]
    public bool HasBackgroundImage => !string.IsNullOrWhiteSpace(BackgroundImagePath);

    public int BackgroundScale { get => _backgroundScale; set => Set(ref _backgroundScale, Math.Clamp(value, 50, 200)); }
    public int BackgroundBlur { get => _backgroundBlur; set => Set(ref _backgroundBlur, Math.Clamp(value, 0, 24)); }
    public int BackgroundBrightness { get => _backgroundBrightness; set => Set(ref _backgroundBrightness, Math.Clamp(value, 30, 170)); }
    public bool BackgroundTranslucent
    {
        get => BackgroundTransparency != BackgroundTransparency.Off;
        set => BackgroundTransparency = value ? BackgroundTransparency.Light : BackgroundTransparency.Off;
    }
    public BackgroundTransparency BackgroundTransparency
    {
        get => _backgroundTransparency;
        set { Set(ref _backgroundTransparency, value); NotifyChanged(nameof(BackgroundTranslucent)); }
    }

    internal bool UsesSparkWallpaper => HasBackgroundImage &&
        string.Equals(BackgroundImagePath, EliteSIP.App.Theme.BackgroundImages.SparkPath, StringComparison.OrdinalIgnoreCase);

    internal bool RemoveSparkWallpaper()
    {
        if (!UsesSparkWallpaper) { return false; }
        SparkWallpaperHandled = true;
        BackgroundImagePath = string.Empty;
        if (Theme == AppearanceMode.Wallpaper) { Theme = AppearanceMode.System; }
        return true;
    }

    internal void ApplySparkWallpaper(string path)
    {
        BackgroundImagePath = path;
        ApplyWallpaperDefaults();
        Theme = AppearanceMode.Wallpaper;
        SparkWallpaperHandled = true;
    }

    internal void ApplyWallpaperDefaults()
    {
        if (!ThemeChosenByUser) { Theme = AppearanceMode.Wallpaper; }
        if (!TransparencyChosenByUser) { BackgroundTransparency = BackgroundTransparency.Light; }
    }

    internal void NotifyBackgroundChanged() => NotifyChanged(nameof(BackgroundImagePath));

    internal void ResetBackground()
    {
        SparkWallpaperHandled = true;
        BackgroundImagePath = string.Empty;
        BackgroundScale = 100;
        BackgroundBlur = 8;
        BackgroundBrightness = 100;
        BackgroundTranslucent = false;
        if (Theme == AppearanceMode.Wallpaper) { Theme = AppearanceMode.System; }
    }

    public AppearanceMode Theme
    {
        get => _theme;
        set => Set(ref _theme, value);
    }

    /// <summary>Язык интерфейса. Меняется только вместе с перезапуском.</summary>
    public LanguageSetting Language
    {
        get => _language;
        set => Set(ref _language, value);
    }

    /// <summary>
    /// Сообщить о языке, ничего не меняя, — чтобы сегменты вернулись к
    /// записанному после отказа от перезапуска.
    /// </summary>
    public void NotifyLanguageChanged() => NotifyChanged(nameof(Language));
}

/// <summary>Учётка и рабочее место — то немногое из них, что видит менеджер.</summary>
public sealed class AccountSettings : Observable
{
    private Guid _profileId = Guid.NewGuid();
    private string _username = string.Empty;
    private string _displayName = string.Empty;
    private string _domain = string.Empty;
    private WorkplaceSite _site = WorkplaceSite.Office;

    /// <summary>Кому принадлежат звонки в истории.</summary>
    ///
    /// <remarks>
    /// Заводится сам при первом запуске и не меняется: история отобрана по нему
    /// жёстко, и смена значения означала бы, что все прежние звонки исчезли.
    /// Профилей в настройках пока один — их список приедет с «Управлением», и
    /// тогда это поле станет ссылкой на выбранный.
    /// </remarks>
    public Guid ProfileId
    {
        get => _profileId;
        set => Set(ref _profileId, value);
    }

    public string Username
    {
        get => _username;
        set => Set(ref _username, value);
    }

    /// <summary>Отображаемое имя: то, что видит собеседник.</summary>
    public string DisplayName
    {
        get => _displayName;
        set => Set(ref _displayName, value);
    }

    /// <summary>Адрес АТС — на чтение: его подставляет переключатель места.</summary>
    public string Domain
    {
        get => _domain;
        set => Set(ref _domain, value);
    }

    public WorkplaceSite Site
    {
        get => _site;
        set => Set(ref _site, value);
    }
}

/// <summary>
/// Настройки приложения. Здесь пока только то, что правит менеджер; закрытая
/// часть приедет с окном «Управление».
/// </summary>
///
/// <remarks>
/// <b>Менеджерские настройки применяются сразу</b> — кнопок «Сохранить» и
/// «Отменить» в том окне нет и быть не может. Отсюда и запись: правка любого
/// поля кладётся на диск тем же движением. В «Управлении» будет иначе — там
/// запись придержана черновиком, потому что администратор правит рабочее место
/// целиком, а не громкость.
///
/// Формат — JSON, как в оригинале (<c>settings.json</c>), и по той же причине:
/// файл читают в поддержке глазами, приложив его к обращению.
/// </remarks>
public sealed class AppSettings : Observable
{
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Куда лечь файлу: <c>LocalApplicationData</c>, а не роуминговый.
    /// </summary>
    ///
    /// <remarks>
    /// Та же развилка, что у журнала: в домене роуминговый профиль ездит по
    /// сети, и настройки рабочего места уехали бы вместе с ним на чужую машину
    /// — вместе с выбранной там гарнитурой.
    /// </remarks>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EliteSIP",
        "settings.json");

    public AccountSettings Account { get; init; } = new();

    public AudioSettings Audio { get; init; } = new();

    public RingtoneSettings Ringtone { get; init; } = new();

    public AppearanceSettings Appearance { get; init; } = new();

    private bool _panelAlwaysOnTop = true;

    public bool PanelAlwaysOnTop
    {
        get => _panelAlwaysOnTop;
        set => Set(ref _panelAlwaysOnTop, value);
    }

    public DtmfSettings Dtmf { get; init; } = new();

    public HistorySettings History { get; init; } = new();

    /// <summary>Административный доступ. Правится только из «Управления».</summary>
    public AdminSettings Admin { get; init; } = new();

    public PbxSettings Pbx { get; init; } = new();

    public QueueSettings Queues { get; init; } = new();

    /// <summary>Защита приёма вызова: этап W9. Правится только из «Управления».</summary>
    public IncomingCallSettings IncomingCall { get; init; } = new();

    /// <summary>Общий фильтр входящих. Правится в Spark или в «Управлении».</summary>
    public CallFilterSettings CallFilter { get; init; } = new();

    /// <summary>Личный автоперевод сотрудника.</summary>
    public AutoTransferSettings AutoTransfer { get; init; } = new();

    public MaintenanceSettings Maintenance { get; init; } = new();

    public SetupSettings Setup { get; init; } = new();

    /// <summary>Что машина знает о панели: этап W10. Правится линией панели, не человеком.</summary>
    public PanelSettings Panel { get; init; } = new();

    /// <summary>Стук по портам: этап W11. Правится только из «Управления».</summary>
    public PortKnockSettings PortKnock { get; init; } = new();

    /// <summary>Где стояла панель. Пишется при закрытии, читается при открытии.</summary>
    public PanelPlacementSettings Placement { get; init; } = new();

    /// <summary>Выбранное оператором место входящего, когда случайная позиция выключена.</summary>
    public IncomingWindowPlacementSettings IncomingPlacement { get; init; } = new();

    /// <summary>Пароль учётки. Шифруется DPAPI — см. `SipCredentials`.</summary>
    public SipCredentials Credentials { get; init; } = new();

    /// <summary>
    /// Прочие профили — кроме активного, который живёт в <see cref="Account"/> и
    /// <see cref="Credentials"/>.
    /// </summary>
    ///
    /// <remarks>
    /// Появились с 0.1.58 ради нескольких номеров сотрудника из Spark: каждый
    /// номер — свой профиль, и переключаются между ними в меню панели. Активный
    /// остаётся в прежних разделах намеренно: их читают телефон, история и
    /// «Управление», и переключение подменяет содержимое, а не адрес.
    /// </remarks>
    public ObservableCollection<ProfileSetting> Profiles { get; init; } = [];

    /// <summary>
    /// Ревизия файла настроек. <c>null</c> — файл записан до того, как
    /// ревизии появились.
    /// </summary>
    public int? Revision { get; set; }

    /// <summary>Текущая ревизия. См. <see cref="Upgrade"/>.</summary>
    public const int CurrentRevision = 5;

    /// <summary>Однократные правки старых файлов. Зовётся при чтении.</summary>
    ///
    /// <remarks>
    /// Ревизия 1 (11 сентября 2026): АРУ выключается. Порт завёл её
    /// включённой по умолчанию, хотя в оригинале она выключена, — и заодно
    /// гасил ручной ползунок усиления. При этом до той же даты АРУ не делала
    /// ничего (см. <c>SpeechGainControl</c>), так что «включено» в старых
    /// файлах — никем не выбранное умолчание, а выключение ничего не меняет на
    /// слух и возвращает ползунок.
    ///
    /// Ревизия 2 (17 октября 2026, 0.1.76): переключатели обработки голоса —
    /// к рекомендуемым, один раз. Тестовая группа, разбирая жалобу на голоса
    /// соседей, могла переставить их как угодно, а сравнивать с MicroSIP надо
    /// на одинаковых настройках (аудит шумодава 17 октября). Трогается только
    /// обработка: шумодав и голоса вокруг включены, АРУ и выравнивание приёма
    /// выключены, обработка Windows — «авто». Устройства, громкость и усиление
    /// остаются, как их выбрал человек: это его гарнитура и его уши.
    ///
    /// Ревизия 5 (ноябрь 2026): записи словаря «номер очереди → название»
    /// убираются. Словарь не срабатывал ни разу (номер очереди в вызов не
    /// попадает), а подписи раздач теперь приезжают из Spark правилами по
    /// имени — старые записи остались бы в списке пустыми строками.
    ///
    /// Ревизия 4 (ноябрь 2026): записи словаря «номер очереди → название»
    /// убираются. Словарь не срабатывал ни разу (номер очереди в вызов не
    /// попадает), а подписи раздач теперь приезжают из Spark правилами по
    /// имени — старые записи остались бы в списке пустыми строками.
    ///
    /// Ревизия 5 (ноябрь 2026): тоны клавиш и сигналы разговора включаются, один
    /// раз. До неё они были выключены по умолчанию, и «выключено» в старых
    /// файлах — никем не выбранное умолчание, как АРУ в ревизии 1; теперь
    /// умолчание то же, что на macOS. Выключить снова — в настройках под мелодией.
    /// </remarks>
    internal void Upgrade()
    {
        if (Revision is null or < 1)
        {
            Audio.AutomaticGainControl = false;
        }

        if (Revision is null or < 2)
        {
            Audio.NoiseSuppression = true;
            Audio.BackgroundVoiceSuppression = true;
            Audio.AutomaticGainControl = false;
            Audio.ReceiveGainControl = false;
            Audio.WindowsProcessing = EliteSIP.Audio.WindowsCaptureProcessing.Auto;
        }

        if ((Revision is null or < 3) && PortKnock.RepeatIntervalSeconds == 600)
        {
            PortKnock.RepeatIntervalSeconds = 3600;
        }
        if (Revision is null or < 4)
        {
            Maintenance.LogToFile = true;
            Maintenance.LogsSipTrace = true;
        }

        if (Revision is null or < 5)
        {
            foreach (var stale in Queues.Queues.Where(queue => queue.Match.Length == 0).ToList())
            {
                Queues.Queues.Remove(stale);
            }
        }

        Revision = CurrentRevision;
    }

    /// <summary>Читает настройки или отдаёт умолчания.</summary>
    ///
    /// <remarks>
    /// Испорченный файл — не повод не запуститься: софтфон без настроек
    /// работает, софтфон, который не открылся, не работает вовсе. Разобранный
    /// разбор уходит в журнал слоем выше, а здесь остаются умолчания.
    /// </remarks>
    internal const string RecoverySuffix = ".last-good";
    internal const string UnreadableSuffix = ".unreadable";
    internal const string ResetMarkerName = ".machine-reset";
    private static readonly object SaveGate = new();
    private static readonly JsonSerializerOptions ReadFormat = new(Format) { RespectNullableAnnotations = true };
    private bool _writesDisabled;

    private static AppSettings ReadSettings(string path)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), ReadFormat)
            ?? throw new JsonException("The settings file contains no profile.");
        settings.Upgrade();
        return settings;
    }

    internal static AppSettings LoadForStartup(string path, out bool recovered)
    {
        recovered = false;
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (File.Exists(Path.Combine(directory, ResetMarkerName))
            && PanelLine.MachineReset.Wipe(directory).Count != 0)
        {
            throw new InvalidDataException("The previous machine reset could not finish.");
        }

        AppSettings? primary = null;
        Exception? failure = null;
        try
        {
            primary = ReadSettings(path);
            if (primary.Setup.IsCompleted)
            {
                return primary;
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            failure = error;
        }

        AppSettings backup;
        try
        {
            backup = ReadSettings(path + RecoverySuffix);
            if (!backup.Setup.IsCompleted)
            {
                throw new InvalidDataException("The recovery copy has no completed profile.");
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            bool backupMissing = error is FileNotFoundException or DirectoryNotFoundException;
            bool hasCallHistory = File.Exists(Path.Combine(directory, "history.db"));
            if (backupMissing && !hasCallHistory)
            {
                if (primary is not null)
                {
                    return primary;
                }

                if (failure is FileNotFoundException or DirectoryNotFoundException)
                {
                    return Fresh();
                }
            }

            throw new InvalidDataException("Could not load the local profile or recover it from disk.", failure ?? error);
        }

        try
        {
            if (File.Exists(path))
            {
                File.Copy(path, path + UnreadableSuffix, overwrite: true);
            }

            backup.Save(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Could not restore the local profile from its recovery copy.", error);
        }

        recovered = true;
        return backup;
    }

    internal void SeedRecoveryCopy(string path)
    {
        lock (SaveGate)
        {
            if (!_writesDisabled && Setup.IsCompleted && !File.Exists(path + RecoverySuffix))
            {
                WriteSettings(path + RecoverySuffix, JsonSerializer.SerializeToUtf8Bytes(this, Format));
            }
        }
    }

    internal void DisableWrites()
    {
        lock (SaveGate)
        {
            _writesDisabled = true;
        }
    }

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;

        try
        {
            if (!File.Exists(path))
            {
                return Fresh();
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Format)
                ?? Fresh();
            settings.Upgrade();
            return settings;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return Fresh();
        }
    }

    /// <summary>
    /// Умолчания с текущей ревизией.
    /// </summary>
    ///
    /// <remarks>
    /// Ревизия ставится сразу: умолчания и есть то, к чему ведут правки
    /// <see cref="Upgrade"/>. Без неё файл новой машины ушёл бы на диск без
    /// ревизии, и на следующем запуске правки сработали бы поверх того, что
    /// человек успел выбрать в первый день.
    /// </remarks>
    private static AppSettings Fresh() => new() { Revision = CurrentRevision };

    /// <summary>Кладёт настройки на диск. Зовётся на каждую правку.</summary>
    ///
    /// <remarks>
    /// Через временный файл с переименованием: запись поверх падает посреди
    /// файла ровно тогда, когда машину выключили кнопкой, и настройки рабочего
    /// места пропадают целиком. Переименование в пределах тома неделимо.
    /// </remarks>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        lock (SaveGate)
        {
            if (_writesDisabled)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(this, Format);
            WriteSettings(path, json);
            if (Setup.IsCompleted)
            {
                WriteSettings(path + RecoverySuffix, json);
            }
        }
    }

    private static void WriteSettings(string path, ReadOnlySpan<byte> json)
    {
        string temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            stream.Write(json);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Подписывает все разделы на запись при первой же правке.</summary>
    ///
    /// <remarks>
    /// Подписка, а не вызов <c>Save</c> из каждого сеттера: сеттеров три
    /// десятка, и забытый в одном из них означал бы настройку, которая
    /// применилась и не пережила перезапуск. Ищется такое неделями.
    /// </remarks>
    public void AutoSave(Action<Exception>? onFailure = null)
    {
        // Список — коллекция, и её правки уведомлением о свойстве не приходят:
        // подписываться надо и на сам список, и на каждый пункт в нём. Без
        // этого переименованная клавиша применяется и не переживает перезапуск.
        //
        // Списков три, и каждый — со своим окном правки. Клавиши здесь были с
        // самого начала, очереди и шаги стука — нет: их правка применялась в
        // памяти, точка «несохранённого» гасла, а на диск не уходило ничего.
        void Watch<T>(ObservableCollection<T> items)
            where T : Observable
        {
            // Переменной, а не локальной функцией: отписка сверяет делегаты по
            // ссылке, и она обязана быть той же, что и при подписке.
            PropertyChangedEventHandler onItemChanged = (_, _) => TrySave(onFailure);

            void WatchItems()
            {
                foreach (var item in items)
                {
                    item.PropertyChanged -= onItemChanged;
                    item.PropertyChanged += onItemChanged;
                }
            }

            items.CollectionChanged += (_, _) =>
            {
                WatchItems();
                TrySave(onFailure);
            };

            WatchItems();
        }

        PropertyChanged += (_, _) => TrySave(onFailure);
        Watch(Dtmf.Macros);
        Watch(Queues.Queues);
        Watch(PortKnock.Steps);
        Watch(CallFilter.Rules);
        Watch(AutoTransfer.Rules);
        Watch(Profiles);

        foreach (var section in new Observable[] { Account, Audio, Ringtone, Appearance, Dtmf, History, Admin, Pbx, Queues, IncomingCall, CallFilter, AutoTransfer, Maintenance, Credentials, Setup, Panel, PortKnock, Placement, IncomingPlacement })
        {
            section.PropertyChanged += (_, _) => TrySave(onFailure);
        }
    }
    private void TrySave(Action<Exception>? onFailure)
    {
        try
        {
            Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Не упасть: диск может быть полон или занят, а настройка уже
            // применена. Сообщить об этом — дело слоя выше.
            onFailure?.Invoke(exception);
        }
    }
}

/// <summary>Сериализатор настроек, собранный при компиляции. См. <c>AppSettings.Format</c>.</summary>
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJson : JsonSerializerContext;
