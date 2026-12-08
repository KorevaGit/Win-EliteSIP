using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using EliteSIP.App.Panel;
using EliteSIP.App.Resources;
using EliteSIP.App.Settings;
using EliteSIP.App.Theme;
using EliteSIP.CallHistory;
using EliteSIP.App.History;
using EliteSIP.App.Admin;
using EliteSIP.AdminAccess;
using EliteSIP.App.Shell;
using EliteSIP.App.FirstRun;
using EliteSIP.App.Incoming;
using EliteSIP.App.PanelLine;
using EliteSIP.Diagnostics;
using EliteSIP.PanelLink;

namespace EliteSIP.App;

// IDisposable у приложения — не церемония: `AppearanceService` подписан на
// статическое событие Windows о смене темы, и неотписанная подписка живёт
// дольше процесса, стреляя по закрытым окнам.
public partial class App : Application, IDisposable
{
    private AppearanceService? _appearance;
    private WindowBackgroundService? _background;
    private AppSettings? _settings;
    private SettingsWindow? _settingsWindow;
    private RuntimeDiagnostics? _runtimeDiagnostics;
    private CallHistoryWindow? _historyWindow;
    private CallHistoryStore? _history;
    private PanelViewModel? _panel;
    private AdministrationWindow? _administrationWindow;
    private AdminAccessState? _access;
    private PanelWindow? _panelWindow;
    private TrayIcon? _tray;
    private SleepGuard? _sleepGuard;
    private AudioGraphMonitor? _audioGraphMonitor;
    private CallGuardProcessMonitor? _callGuardProcesses;
    private DispatcherTimer? _sleepPolicyTimer;
    private PhoneService? _phone;
    private IncomingCallPresenter? _incoming;
    private PanelLineHost? _panelLine;
    private UpdateService? _updates;
    private SingleInstance? _instance;
    private string[] _launchArgs = [];
    private ResponsivenessWatch? _responsiveness;

    /// <summary>Решает, переживать ли непойманное исключение интерфейса.</summary>
    private readonly Shell.CrashGuard _crashGuard = new();
    private NetworkWatch? _networkWatch;

    /// <summary>Повод переподключиться, отложенный до конца разговора.</summary>
    private string? _reconnectAfterCall;

    /// <summary>Часы запуска: от входа в OnStartup — для строки «запуск» в журнале.</summary>
    private readonly System.Diagnostics.Stopwatch _startup = new();

    /// <summary>
    /// Этапы запуска с длительностью каждого — в строку замера.
    /// </summary>
    ///
    /// <remarks>
    /// Сводной «нашей подготовки» мало: 0.1.61 показал 2,6–3,5 с на машине
    /// разработчика, и понять, что из этого история, звук или окно, было не по
    /// чему.
    /// </remarks>
    private readonly List<string> _marks = [];
    private long _lastMark;

    private void Mark(string stage)
    {
        var now = _startup.ElapsedMilliseconds;
        _marks.Add($"{stage} {now - _lastMark}");
        _lastMark = now;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _startup.Restart();

        // WPF selects hardware acceleration when available and falls back to
        // software itself. Forcing CPU rendering penalizes live resize and
        // shadows even with a plain background, so CPU rendering is chosen only
        // for drivers known to break WPF, or by Spark, the user or a launch key.
        // Settings are not read yet: the splash gets the automatic choice.
        _launchArgs = e.Args;
        RenderingPolicy.Apply(null, _launchArgs);

        base.OnStartup(e);
        // InitializeComponent has loaded the icon dictionaries before a WPF
        // splash can render or process dispatcher work.
        Shell.StartupSplash.Show();

        // Необработанное исключение в потоке интерфейса кладёт софтфон молча:
        // окно исчезает, в системном журнале остаётся только код 0xE0434352.
        // Оператор в этот момент видит, что телефон пропал, и звонить в
        // поддержку ему не с чего — поэтому падение обязано оставлять след.
        //
        // И с 0.1.67 — по возможности переживается: какое исключение стоит
        // падения, а какое нет, решает `CrashGuard`.
        DispatcherUnhandledException += (_, failure) =>
        {
            failure.Handled = _crashGuard.ShouldSurvive(failure.Exception);
            Record(failure.Exception, failure.Handled);
        };

        // Падение фоновой работы — тоже падение, и до сих пор оно не оставляло
        // ни строки. Работ вида `_ = ЧтоТоAsync()` в приложении с десяток —
        // линия панели, отзыв, обновления, — и молча умершая линия выглядит не
        // ошибкой, а тем, что предустановки «почему-то перестали приезжать».
        AppDomain.CurrentDomain.UnhandledException += (_, failure) =>
        {
            if (failure.ExceptionObject is Exception error)
            {
                Record(error);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, failure) =>
        {
            Record(failure.Exception, survived: true);

            // Иначе исключение доедет до финализатора и уронит процесс целиком:
            // софтфон не должен закрываться из-за того, что не ответил канал.
            failure.SetObserved();
        };

        // Идёт установка — не мешать ей.
        //
        // Запуск посреди установки занимает файлы, которые установщик ещё не
        // заменил, и тихая установка на первом же занятом файле отменяется,
        // оставляя смесь старых и новых библиотек. 11 сентября 2026 так
        // сорвались 0.1.49, 0.1.50 и 0.1.51: софтфон закрывался под
        // установщик, оператор через десять секунд запускал его снова —
        // установка откатывалась, и поднимать после неё было уже нечего.
        //
        // С 0.1.53 установщик кладёт exe последним, а прежний на время
        // копирования переименовывает, так что запуститься посреди копирования
        // нечему. Сюда попадает только запуск в последние секунды установки —
        // файлы уже заменены, а установщик ещё жив. Его и дожидаемся молча, а
        // не уходим с окном «идёт обновление»: такое окно, висящее без ответа,
        // обновляльщик принимал за работающий софтфон и не поднимал настоящий.
        // Ожидание и отказ ниже молчали, и после обновления 0.1.58 это стоило
        // разбора вслепую: обновляльщик поднял софтфон в 08:24:10, а процесс,
        // работавший дальше, появился в 08:24:55 — и ни строки о том, что было
        // между. Настройки ещё не прочитаны, поэтому строка пишется напрямую.
        if (!e.Args.Contains("--after-setup"))
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            Shell.SetupInProgress.WaitForExit(TimeSpan.FromMinutes(2));
            if (waited.ElapsedMilliseconds > 1000)
            {
                EarlyLog($"запуск ждал конца установки {waited.ElapsedMilliseconds} мс");
            }
        }

        // Вторая копия только будит первую и выходит: две копии пишут один файл
        // настроек и теряют правки администратора молча.
        const string restartPrefix = "--restart-after=";
        if (e.Args.FirstOrDefault(arg => arg.StartsWith(restartPrefix, StringComparison.Ordinal)) is { } restart &&
            int.TryParse(restart.AsSpan(restartPrefix.Length), out int previousPid) &&
            previousPid != Environment.ProcessId)
        {
            try
            {
                using var previous = System.Diagnostics.Process.GetProcessById(previousPid);
                if (!previous.WaitForExit(15000))
                {
                    Shutdown();
                    return;
                }
            }
            catch (ArgumentException) { }
        }

        _instance = SingleInstance.Claim();
        if (_instance is null)
        {
            EarlyLog("запуск: софтфон уже работает — поднят его экран, этот экземпляр выходит");
            Shutdown();
            return;
        }

        _instance.Watch(() => Dispatcher.BeginInvoke(ShowPanel));
        Mark("экземпляр");

        // Только у экземпляра, который остаётся работать: второй выходит сразу.
        Shell.CrashGuard.RegisterRestart(EarlyLog);

        // Порядок важен: настройки читаются до языка, язык — до палитры, палитра
        // — до первого окна. Иначе панель успевает нарисоваться английской и
        // светлой и перекрашивается на глазах.
        try
        {
            _settings = AppSettings.LoadForStartup(AppSettings.DefaultPath, out bool recovered);
            if (recovered) { EarlyLog("профиль восстановлен из резервной копии"); }
        }
        catch (InvalidDataException error)
        {
            EarlyLog($"профиль недоступен: {error.Message} {error.InnerException?.GetType().Name}");
            OfferProfileRecoveryArchive();
            Shutdown();
            return;
        }

        try { _settings.SeedRecoveryCopy(AppSettings.DefaultPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            EarlyLog($"резервная копия профиля не сохранена: {error.GetType().Name}");
        }
        _settings.AutoSave(error => EarlyLog($"профиль не сохранён: {error.GetType().Name}"));
#if !DEBUG
        AutoStart.ApplyDefault();
#endif

        Strings.Apply(Chosen(_settings.Appearance.Language));

        // Замок на «Управление» один на приложение и восстанавливается из
        // настроек: пароль там лежит солью с хэшем, а не текстом.
        _access = new AdminAccessState(_settings.Admin.ToCredential());

        _appearance = new AppearanceService(this) { Appearance = _settings.Appearance.Theme };
        _background = new WindowBackgroundService(this, _settings.Appearance, _appearance, Log);

        // Подписка до первого `Apply`: первое же окно должно открыться с
        // полосой заголовка нужного тона, а не перекраситься на глазах.
        SystemCaption.Watch(() => _appearance!.IsDark);
        _appearance.Apply();
        Mark("настройки и палитра");
        _settings.Panel.ApplyRenderingAssignment();
        Log(RenderingPolicy.Describe(_settings.Panel.SelectedRendering, RenderingPolicy.Apply(_settings.Panel.SelectedRendering, _launchArgs)));
        _settings.Panel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName != nameof(PanelSettings.SelectedRendering)) { return; }
            Dispatcher.BeginInvoke(() => Log(RenderingPolicy.Describe(_settings.Panel.SelectedRendering,
                RenderingPolicy.Apply(_settings.Panel.SelectedRendering, _launchArgs))));
        };

        // Решение о мастере пишется в журнал до мастера, а не после.
        //
        // Прежде экземпляр, встретивший человека мастером, не оставлял следов
        // вовсе: первая запись в журнал идёт ниже по этой же функции, а до неё
        // дело доходит только у настроенной машины. Мастер, появившийся на
        // машине, которая настроена, выглядел поэтому необъяснимо — разбирать
        // его было нечем, и разбор стоил половины дня.
        Log($"запуск: настройки {AppSettings.DefaultPath}"
            + $", файл {(System.IO.File.Exists(AppSettings.DefaultPath) ? "есть" : "НЕТ")}"
            + $", настроена={_settings.Setup.IsCompleted}"
            + $", ключи запуска=[{string.Join(' ', e.Args)}]"
            + $", заводская настройка: канал={(FirstRun.FirstRunViewModel.HasChannel ? "есть" : "нет")}");

        // Ненастроенная машина встречает мастер, а не панель: панель без
        // добавочного и адреса не зазвонит, а «Управление» на такой машине
        // обязано быть заперто раньше пароля.
        if (!_settings.Setup.IsCompleted || e.Args.Contains("--first-run"))
        {
            if (!RunFirstRun())
            {
                Shutdown();
                return;
            }
        }

        // История: настоящее хранилище с W7. Показательные записи, если их
        // просили ключом, ложатся в отдельный файл — чужую историю ими не
        // портим.
        _history = new CallHistoryStore(new CallHistoryStore.Settings(
            Path.Combine(
                Path.GetDirectoryName(AppSettings.DefaultPath)!,
                e.Args.Contains("--demo") ? "history-demo.db" : "history.db")), Log);
        Log(_history.DiagnosticSummary());
        Mark("история");

        _panel = new PanelViewModel
        {
            ShowSettings = new RelayCommand(_ => ShowSettings()),
            ShowHistory = new RelayCommand(_ => ShowHistory()),
            Quit = new RelayCommand(_ => Quit()),
            Audio = _settings.Audio,
            ShowsVolume = _settings.Appearance.ShowsPanelVolume,
        };
        _settings.Appearance.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(AppearanceSettings.ShowsPanelVolume))
            {
                _panel.ShowsVolume = _settings.Appearance.ShowsPanelVolume;
            }
        };

        // Окно входящего вызова вместе с защитой от автокликеров (W9). Мигает
        // при этом кнопка панели в панели задач — своей у карточки вызова нет.
        _callGuardProcesses = new CallGuardProcessMonitor(() =>
            _settings.Panel.IsManaged && _settings.IncomingCall.IsEnabled && _settings.IncomingCall.ObserveAutomationProcesses, Log);
        _incoming = new IncomingCallPresenter(
            Log,
            () => _panelWindow is null ? 0 : new WindowInteropHelper(_panelWindow).Handle)
        {
            SyntheticAttempt = _callGuardProcesses.OnSyntheticAttempt,
            RestorePlacement = () => _settings.IncomingPlacement.Origin,
            SavePlacement = origin => _settings.IncomingPlacement.Origin = origin,
        };

        // Телефон: то, что связывает панель с сигнализацией, звуком и историей.
        _phone = new PhoneService(_settings, _panel, _history, _incoming, Dispatcher, Log);
        _phone.SipTrace = (outgoing, data) =>
        {
            if (_settings.Maintenance.LogToFile)
            {
                Volatile.Read(ref _logFile)?.WriteSipTrace(outgoing, data);
            }
        };
        _phone.IncomingOffered = () =>
        {
            if (Dispatcher.CheckAccess()) { _updates?.HideOfferForCall(); }
            else { _ = Dispatcher.BeginInvoke(() => _updates?.HideOfferForCall()); }
        };
        _phone.Answered = () => Dispatcher.BeginInvoke(ShowPanel);
        _phone.RecoverConnection = () => Reconnect("канал закрыт");
        _phone.HeadsetAttention = on =>
        {
            if (_panelWindow is null) { return; }
            nint handle = new System.Windows.Interop.WindowInteropHelper(_panelWindow).Handle;
            if (on) { Incoming.IncomingCallWindow.FlashTaskbar(handle); }
            else { Incoming.IncomingCallWindow.StopFlashingTaskbar(handle); }
        };
        Mark("телефон");
        _responsiveness = new ResponsivenessWatch(Dispatcher, Log);

        // Рингтон входящего. Настройка его обещала с самого начала, а играть
        // было нечем: звонок на Windows не звонил вовсе, и входящий выдавала
        // только карточка на экране — то есть на машине, от которой оператор
        // отвернулся, ничто.
        //
        // Устройство читается на каждый звонок, а не запоминается: гарнитуру
        // переключают между звонками чаще, чем перезапускают программу.
        _incoming.StartRingtone = () =>
        {
            if (!_settings.Ringtone.IsEnabled)
            {
                return;
            }

            _phone.Sounds.StartRingtone(
                _settings.Ringtone.CustomSoundPath,
                _settings.Ringtone.Volume,
                _settings.Ringtone.Output is RingtoneOutput.CallDevice
                    ? _settings.Audio.OutputDeviceId
                    : null);
        };

        _incoming.StopRingtone = _phone.Sounds.StopRingtone;

        _panel.CallOrHangUp = new RelayCommand(async _ =>
        {
            if (_panel.IsInCall)
            {
                await _phone.HangUpAsync();
            }
            else
            {
                await _phone.PlaceCallAsync(_panel.DialedNumber);
            }
        });

        _panel.ToggleHold = new RelayCommand(async _ => await _phone.ToggleHoldAsync());
        _panel.ToggleMicrophone = new RelayCommand(_ => _phone.ToggleMicrophone());
        _panel.KeyPressed = key =>
        {
            if (!_settings.Audio.MutesSystemSounds)
            {
                _phone.Sounds.PlayKeyTone(key, _settings.Audio.OutputDeviceId);
            }
        };
        _panel.StartConference = new RelayCommand(async _ => await _phone.StartConferenceAsync());
        _panel.Transfer = new RelayCommand(async _ => await _phone.TransferAsync(_panel.TransferNumber));

        _panel.SendMacro = new RelayCommand(async parameter =>
        {
            if (parameter is MacroViewModel macro)
            {
                await _phone.SendMacroAsync(macro);
            }
        });

        // «Не беспокоить» снимает регистрацию до конца сеанса и в настройки не
        // пишется: «выключил в пятницу, в понедельник не понял, почему тихо» —
        // не то состояние, в котором софтфон должен встречать рабочий день.
        _panel.PropertyChanged += async (_, change) =>
        {
            if (change.PropertyName is nameof(PanelViewModel.IsOfflineByChoice))
            {
                if (_panel.IsOfflineByChoice)
                {
                    await _phone.DisconnectAsync();
                }
                else
                {
                    await _phone.ConnectAsync();
                }
            }
        };

        var model = _panel;

        SyncMacros();

        // Клавиши меняет не только «Управление»: предустановка из Spark кладёт
        // их прямо в настройки, и до 0.1.59 панель узнавала об этом только
        // после перезапуска — предустановка «применялась», а клавиши на экране
        // оставались прежние. Правки склеиваются: предустановка чистит список
        // и добавляет по одной, и перестраивать панель на каждую незачем.
        var macrosPending = false;
        void MacrosChanged()
        {
            if (macrosPending)
            {
                return;
            }

            macrosPending = true;
            Dispatcher.BeginInvoke(() =>
            {
                macrosPending = false;
                SyncMacros();
            });
        }

        _settings.Dtmf.Macros.CollectionChanged += (_, _) => MacrosChanged();
        _settings.Dtmf.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(DtmfSettings.MacroColumns)
                or nameof(DtmfSettings.MacroHeight)
                or nameof(DtmfSettings.MacroHeightIsManual))
            {
                MacrosChanged();
            }
        };
        PanelDemo.Apply(model, _settings, e.Args);

        if (e.Args.Contains("--demo"))
        {
            HistoryDemo.Seed(_history, _settings.Account.ProfileId);
        }

        KeepWindowsOnTop();

        _panelWindow = new PanelWindow(model)
        {
            Topmost = _settings.PanelAlwaysOnTop,
            ReadMicrophoneLevel = () => _phone?.TakeCallLevels()?.Voice ?? 0,
            // Панель, поставленную в угол над CRM, каждый запуск выбрасывало на
            // середину экрана. Это то, что на Windows замечают в первый же день.
            RestorePlacement = () => _settings.Placement is { Left: { } left, Top: { } top }
                ? (left, top)
                : null,
            SavePlacement = (left, top) =>
            {
                _settings.Placement.Left = left;
                _settings.Placement.Top = top;
            },
            RestoreSize = () => _settings.Placement is { Width: { } width, Height: { } height }
                ? (width, height)
                : null,
            SaveSize = (width, height) =>
            {
                _settings.Placement.Width = width;
                _settings.Placement.Height = height;
            },
        };

        _panelWindow.Show();
        Mark("панель");

        // Значок в области уведомлений — второй вход к панели и единственный
        // выход из приложения при спрятанной панели.
        _tray = new TrayIcon(model, new TrayIcon.TrayActions(
            IsPanelVisible: () => _panelWindow is not null && PanelToggle.IsShown(_panelWindow),
            TogglePanel: TogglePanel,
            ShowHistory: ShowHistory,
            ShowSettings: ShowSettings,
            ToggleOffline: () => model.IsOfflineByChoice = !model.IsOfflineByChoice,
            Quit: Quit));

        // Прятать панель за значок можно только если значок встал: иначе
        // приложение окажется запущенным, невидимым и без выхода.
        _panelWindow.AllowsClosing = !_tray.IsAdded;
        Mark("значок");

        _audioGraphMonitor = new AudioGraphMonitor(Log);
        _sleepGuard = new SleepGuard(Log);
        void UpdateSleepPolicy()
        {
            var policy = _settings.Panel.Mode == PanelMode.Managed ? _settings.Panel.SleepPolicy : null;
            bool hold = model.IsInCall || (policy is { IsValid: true }
                ? policy.ShouldHold(model.IsOfflineByChoice, model.Registration == RegistrationState.Registered,
                    TimeOnly.FromDateTime(DateTime.Now))
                : !model.IsOfflineByChoice);
            _sleepGuard?.Update(hold);
        }

        UpdateSleepPolicy();
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(PanelViewModel.IsOfflineByChoice) or nameof(PanelViewModel.Registration)
                or nameof(PanelViewModel.IsInCall))
            {
                UpdateSleepPolicy();
            }
        };
        _sleepPolicyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _sleepPolicyTimer.Tick += (_, _) => UpdateSleepPolicy();
        _sleepPolicyTimer.Start();

        // Линия панели (W10): предустановки раз в два часа, отзыв раз в
        // пятнадцать минут. Заводится после панели и телефона, потому что
        // применение приехавшего трогает и то, и другое.
        _panelLine = new PanelLineHost(
            _settings,
            _access,
            // Помеха ровно двух видов: разговор и открытое «Управление». Второе
            // потому, что правки там копятся в памяти и пишутся разом по
            // «Сохранить»: применить предустановку в этот момент значит либо
            // потерять её по «Отменить», либо затереть ею несохранённое.
            isBlocked: () => model.IsInCall || _administrationWindow is { IsLoaded: true },
            reset: ResetMachine,
            log: Log)
        {
            // Конфигурация из Spark сменила номер, пароль или площадку, либо
            // предустановка — адрес АТС. Без этого новый номер начинал бы
            // работать только после перезапуска (так было в macOS 0.1.50).
            Reregister = Reconnect,
            AudioRestartRequested = ScheduleAudioRestart,
            AnnounceNumber = number => model.Notice = Strings.Format("PanelNumberChanged", number),
            BuildSupportArchive = destination => BuildSupportArchiveAsync(destination),
        };

        _panelLine.Start();
        Mark("линия панели");

        // Журнал машины для Spark: регистрация, звонки, ошибки — раз в пять
        // минут пачкой на канал. Как на macOS с 0.1.60.
        ClientEventLog.Shared.Start(() => _settings!, Log);
        ClientEventLog.Shared.BeginSession();
        var audioMode = EliteSIP.Audio.WmmeVoiceAudioEngine.IsSelected ? "WMME" : "WASAPI";
        ClientEventLog.Shared.Record(ClientEventLog.Kind.AudioBackend, ClientEventLog.Level.Info, audioMode);
        ReportConfirmedUpdate();

        // Линия обновлений (W12). Будильник у неё общий с предустановками: канал
        // один, и два независимых срока на нём разошлись бы через полгода.
        _updates = new UpdateService(
            isBusy: () => _phone?.BlocksUpdateOffer == true || model.IsInCall,
            announce: version => Log(version is null
                ? "обновление больше не ждёт"
                : $"обновление {version} ждёт решения оператора"),
            alsoCheckPresets: () => _ = _panelLine?.CheckAsync(),
            log: Log,
            schedule: _settings.Maintenance)
        {
            ShowOffer = _panelWindow.SetUpdateOffer,
            PrepareForRestart = PrepareForUpdateRestart,
        };

        _panelWindow.InstallUpdate = _updates.InstallNow;
        _panelWindow.DismissUpdate = _updates.DismissOffer;
        _updates.Start(installStaged: !e.Args.Contains("--after-setup"));
        Mark("обновления");

        // Помеха ушла — доложить отложенное. Разговор кончился виден по той же
        // отметке, по которой линия его и ждала.
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(PanelViewModel.IsInCall) && !model.IsInCall)
            {
                _panelLine?.HostBecameIdle();

                if (_reconnectAfterCall is { } pending)
                {
                    _reconnectAfterCall = null;
                    Reconnect(pending);
                }

                _updates?.OfferAfterCall();
            }
        };

        // Смена площадки: пересчитать адрес АТС и переподключиться.
        //
        // Прежде переключатель «Офис / Из дома» не делал ничего вовсе. Он менял
        // `Account.Site`, а адрес живёт в `Account.Domain`, и пересчитывал его
        // только «Сохранить» в «Управлении» да активация по ключу. Оператор
        // выбирал «Из дома», видел прежний адрес — и регистрация продолжала
        // идти на внутренний, недостижимый снаружи.
        // Подпись профиля из ключа — см. `PhoneService.ProfileLabel`. Сменилась
        // (новый ключ) — капсула обновляется сразу, а не после перерегистрации.
        _settings.Account.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(AccountSettings.DisplayName) or nameof(AccountSettings.Username))
            {
                // И номер, и подпись — сразу. Номер прежде обновлялся только
                // сменой состояния регистрации, и после «Сохранить» с новым
                // добавочным капсула показывала старый.
                _panel.StatusTitle = _settings.Account.Username.Length > 0 ? _settings.Account.Username : "—";
                _panel.StatusLabel = PhoneService.ProfileLabel(_settings);
            }
        };

        _panel.StatusLabel = PhoneService.ProfileLabel(_settings);

        // Профили для меню капсулы: активный и сохранённые — номера сотрудника
        // из Spark. Подпись — как у капсулы: «номер · подпись».
        _panel.ReadProfiles = () =>
        {
            static string Title(string number, string label) =>
                label.Length > 0 && label != number ? $"{number} · {label}" : number;

            var active = new ProfileChoice(
                _settings.Account.ProfileId,
                Title(_settings.Account.Username, _settings.Account.DisplayName),
                IsActive: true);

            return [active, .. _settings.Profiles.Select(profile =>
                new ProfileChoice(profile.ProfileId, Title(profile.Username, profile.DisplayName), IsActive: false))];
        };

        // Переключение снимает регистрацию, поэтому в разговоре капсула не
        // нажимается (`CanOpenProfileMenu`); здесь — перерегистрация на новом
        // номере, и подпись капсулы обновится через `Account.PropertyChanged`.
        _panel.SwitchProfile = profileId =>
        {
            if (_panel.IsInCall || !_settings.SwitchProfile(profileId))
            {
                return;
            }

            Log($"профиль переключён на {_settings.Account.Username}");
            Reconnect("смена профиля");
        };

        _settings.Account.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is not nameof(AccountSettings.Site))
            {
                return;
            }

            var wanted = _settings.Account.Site is WorkplaceSite.Remote
                ? _settings.Pbx.RemoteAddress
                : _settings.Pbx.OfficeAddress;

            // Пустой адрес не затирает прежний: у машины бывает заполнена
            // только одна половина пары, и переключение на пустую сторону
            // означало бы рабочее место, которому некуда регистрироваться.
            if (wanted.Length > 0)
            {
                _settings.Account.Domain = wanted;
            }

            Reconnect(_settings.Account.Site is WorkplaceSite.Remote
                ? "переключение на работу из дома"
                : "переключение на работу из офиса");
        };

        // Выключение Windows и выход из системы: снять регистрацию, пока нас
        // ещё не убили. Без этого сервер две минуты раздаёт вызовы на
        // выключенную машину.
        SessionEnding += (_, args) =>
        {
            Log($"завершение сеанса Windows: {args.ReasonSessionEnding}");
            ClientEventLog.Shared.NoteShutdown($"завершение сеанса Windows: {args.ReasonSessionEnding}");
            LeaveTheAir(TimeSpan.FromSeconds(2));
        };

        // Пробуждение и смена сети — то, чего у настольного телефона не бывает,
        // а у ноутбука бывает дважды в день.
        //
        // После сна сокет мёртв, а в `Contact` стоит вчерашний адрес; после
        // переезда с одной сети в другую открытый на шлюзе порт выдан адресу,
        // которого у нас больше нет. И то и другое лечится одним и тем же —
        // поднять связь заново, а стук переиграть.
        _runtimeDiagnostics = new RuntimeDiagnostics(_settings, Log);
        _networkWatch = new NetworkWatch(
            () => Dispatcher.BeginInvoke(() => Reconnect("сеть сменилась")),
            () => Dispatcher.BeginInvoke(() =>
            {
                Reconnect("машина проснулась");
                _phone?.CheckAudioSoon("машина проснулась");
            }),
            () => _phone?.HasLocalRouteChanged() == true,
            Log);

        // Регистрация поднимается сама при запуске — как в оригинале
        // (автоподключение). Ждать нажатия оператора нельзя: софтфон, который
        // после включения машины молчит, пропускает первые звонки смены.
        Mark("сеть");
        var beforeConnect = _startup.ElapsedMilliseconds;
        _ = _phone.ConnectAsync();
        var afterConnect = _startup.ElapsedMilliseconds;

        // Замер запуска — в журнал. Жалоба «долго открывается» без чисел не
        // разбирается: на машине разработчика всё быстро, а тормозит у
        // оператора на старом ПК, и сравнить нечем. Отдельно — время до
        // `OnStartup` (загрузка рантайма и сборок, на свежеустановленных файлах
        // сюда же ложится проверка антивирусом), отдельно — наша работа.
        // «Выпуск жив» — не сразу, а через минуту: падение в первые секунды
        // после подъёма панели тоже означает выпуск, который не работает.
        // Отметку ждёт аварийный путь обновляльщика.
        var alive = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        alive.Tick += (_, _) =>
        {
            alive.Stop();
            PanelLine.UpdateHandoff.MarkStarted(
                typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0), Log);
        };
        alive.Start();

        var sinceProcess = (int)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        Log($"запуск: панель готова через {sinceProcess} мс от старта процесса "
            + $"(рантайм до OnStartup {sinceProcess - (int)_startup.ElapsedMilliseconds} мс, "
            + $"наша подготовка {beforeConnect} мс, подъём регистрации {afterConnect - beforeConnect} мс; "
            + $"этапы: {string.Join(", ", _marks)})");

        _panelWindow.ContentRendered += (_, _) =>
        {
            var painted = (int)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            Log($"запуск: панель на экране через {painted} мс от старта процесса");
        };

        // Тот же ключ, что в оригинале: снимок окна настроек нужен для сверки
        // раскладки, а дотянуться до него скриптом иначе нечем — окно
        // открывается из панели, а панель до фокуса не доходит.
        if (e.Args.Contains("--open-history"))
        {
            ShowHistory();
        }

        if (e.Args.Contains("--open-admin"))
        {
            ShowAdministration();
        }

        var opened = Array.IndexOf(e.Args, "--open-settings");
        if (opened >= 0)
        {
            ShowSettings();

            // Разделом можно назвать нужный: снимок сверяют по разделам, а
            // щёлкать по списку скрипту нечем.
            if (opened + 1 < e.Args.Length
                && Enum.TryParse<SettingsSectionKind>(e.Args[opened + 1], ignoreCase: true, out var section))
            {
                _settingsWindow!.Model.Section = section;
            }
        }
    }

    /// <summary>Во что обращается выбор языка. <c>null</c> — «как в системе».</summary>
    private static CultureInfo? Chosen(LanguageSetting language) => language switch
    {
        LanguageSetting.Russian => CultureInfo.GetCultureInfo("ru"),

        // Английский задаётся инвариантной культурой, а не «en»: нейтральный
        // каталог ресурсов и есть английский, и просить «en» значило бы искать
        // каталог, которого нет, чтобы после отката прийти к тому же самому.
        LanguageSetting.English => CultureInfo.InvariantCulture,
        _ => null,
    };

    /// <summary>
    /// «Поверх всех окон» — для всех окон программы сразу, как на Linux: иначе
    /// панель поверх закрывала бы настройки, журнал и «Управление». Окно
    /// входящего поверх всегда, правило его не трогает.
    /// </summary>
    private void KeepWindowsOnTop()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is Window window && FollowsAlwaysOnTop(window) && _settings is { } settings)
            {
                window.Topmost = settings.PanelAlwaysOnTop;
            }
            }));
    }

    private void ApplyAlwaysOnTop(bool value)
    {
        foreach (Window window in Windows)
        {
            if (FollowsAlwaysOnTop(window))
            {
                window.Topmost = value;
            }
        }
    }

    private static bool FollowsAlwaysOnTop(Window window) => window is not IncomingCallWindow;

    /// <summary>
    /// Открывает настройки — или поднимает уже открытые.
    /// </summary>
    ///
    /// <remarks>
    /// Второе окно настроек поверх первого — это две правды об одной настройке:
    /// в одном окне тумблер включён, в другом выключен, и запишется тот, по
    /// которому щёлкнули последним.
    /// </remarks>
    private void ShowSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            RestoreWindow(_settingsWindow);
            return;
        }

        // Линия обновлений — та же самая, что и в «Управлении»: одна служба на
        // приложение, два окна её показывают. Второй экземпляр означал бы два
        // независимых такта опроса на одном канале.
        SettingsViewModel? model = null;
        model = new SettingsViewModel(_settings!)
        {
            OnPanelAlwaysOnTopChanged = value =>
            {
                ApplyAlwaysOnTop(value);
            },
            Updates = _updates is null ? null : new UpdatesViewModel(_updates),

            // Стук по портам прямо сейчас. Нужен, когда из дома перестало
            // подключаться без видимой причины: у домашнего интернета сменился
            // адрес, а шлюз помнит прежний.
            OnRepairNetwork = () =>
            {
                // Место закреплено за офисом: снаружи стучаться незачем.
                // Проверка и здесь, а не только погашенной кнопкой.
                if (model!.IsNetworkRepairLocked)
                {
                    model.ReportSupport(Strings.Get("SupportNetworkRepairLocked"), SupportArea.Network);
                    return;
                }

                Reconnect("исправление сети");
                model!.ReportSupport(Strings.Get("SupportNetworkRepaired"), SupportArea.Network);
            },

            // Предустановки по кнопке: такт двухчасовой, а разбирают здесь и
            // сейчас.
            OnCheckPresets = () =>
            {
                if (_panelLine is not null)
                {
                    _ = _panelLine.CheckMachineAsync();
                }

                _ = _panelLine?.CheckAsync();
                model!.ReportSupport(Strings.Get("SupportPresetsAsked"), SupportArea.Presets);
            },

            OnCollectLogs = () => _ = CollectSupportArchiveAsync(model!),
            OnRunSelfTest = () => _ = RunAudioSelfTestAsync(model!),
            OnStopSelfTest = () => _phone?.SelfTest.RequestAbort(),
            OnSaveRecording = () => SaveSelfTestRecording(model!),
            OnPlayRecording = () =>
            {
                if (_phone is { IsCallActive: false } phone && !phone.SelfTest.IsRunning
                    && phone.SelfTest.ReadLastRecording() is { } recording)
                {
                    var audio = model!.Settings.Audio;
                    phone.Sounds.PreviewRecording(recording.Samples, recording.SampleRate, audio.PlaybackVolume, audio.OutputDeviceId);
                }
            },
            ReadMeters = () => _phone is null
                ? default
                : new AudioMeterReading(
                    _phone.SelfTest.IsRunning,
                    _phone.IsCallActive,
                    _phone.SelfTest.TakeLevels() ?? _phone.TakeCallLevels()),
            OnReturnOnline = () => _panelLine?.ReturnOnline() ?? Task.CompletedTask,

            // Закреплённый в Spark формат работы: пароль спрашивает то же окно,
            // что и перед «Управлением», но после входа оставляет человека в
            // «Работе».
            Access = _access,
            OnUnlockWorkplace = () =>
            {
                var unlock = new AdminUnlockWindow(_settings!, _access!, _appearance!, AdminUnlockPurpose.Workplace)
                {
                    Owner = _settingsWindow,
                };

                if (unlock.ShowDialog() is not true)
                {
                    return false;
                }

                Log("пароль настроек открыт: снять закрепление формата работы");
                return true;
            },
            OnWorkplaceWentOffline = () =>
            {
                Log("оффлайн: закреплённый формат работы сменён по паролю настроек");
                ClientEventLog.Shared.Record(
                    ClientEventLog.Kind.Config,
                    ClientEventLog.Level.Warning,
                    "Закреплённый формат работы сменён на месте по паролю настроек — машина в оффлайне");
            },
            OnWorkplaceChanged = () => _ = _panelLine?.CheckMachineAsync(),
        };

        var settings = model;

        _settingsWindow = new SettingsWindow(settings, _appearance!, _phone!.Sounds);
        _settingsWindow.AdministrationRequested += ShowAdministration;
        _settingsWindow.RestartRequested += Restart;

        // Машину увели в оффлайн из «Управления» или вернули в онлайн, пока
        // настройки открыты, — кнопка и строка «Связь» обязаны это показать.
        Action refreshLink = settings.RefreshLink;
        if (_panelLine is not null)
        {
            _panelLine.StateChanged += refreshLink;
        }

        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;

            // Пароль, открытый ради «Работы», живёт до закрытия настроек — как на
            // macOS. Открытое «Управление» запрёт его само, своим закрытием.
            if (_administrationWindow is null)
            {
                _access?.Lock();
            }
            if (_panelLine is not null)
            {
                _panelLine.StateChanged -= refreshLink;
            }
        };
        _settingsWindow.Show();
    }

    /// <summary>Спрашивает пароль и открывает «Управление».</summary>
    ///
    /// <remarks>
    /// Замок один на приложение (<c>AdminAccessState</c>) и запирается обратно
    /// вместе с закрытием окна — смотри обработчик <c>Closed</c> ниже.
    ///
    /// Порт сперва держал его открытым до конца сеанса, рассудив, что
    /// администратор, закрывший окно ради взгляда на панель, не должен вводить
    /// пароль дважды. Это оказалось той же ошибкой, которую оригинал уже
    /// пережил и починил 17 августа 2026: закрывший окно администратор чаще
    /// всего не «сейчас вернётся», а ушёл — и оставил рабочее место открытым
    /// до конца смены. Пароль, который спрашивают один раз за смену, не
    /// защищает ничего.
    /// </remarks>
    private void ShowAdministration()
    {
        if (_administrationWindow is { IsLoaded: true })
        {
            RestoreWindow(_administrationWindow);
            return;
        }

        // Спрашивается один раз за сеанс — но спрашивается всегда, даже когда
        // пароля нет: на незащищённой машине окно не просит ничего, а
        // предупреждает. Открытые настройки не делают правку менее
        // последствийной, и знать об этом надо до, а не после.
        if (!_access!.IsUnlocked)
        {
            var unlock = new AdminUnlockWindow(_settings!, _access, _appearance!)
            {
                Owner = _settingsWindow,
            };

            if (unlock.ShowDialog() is not true)
            {
                return;
            }

            // Открытый пароль снимает и закрепление формата работы, пока
            // «Управление» открыто.
            (_settingsWindow?.Model)?.RefreshWorkplace();
        }

        // Раздел «Поддержка» заводится только вместе с линией: без неё показывать
        // в нём нечего, а кнопки обещали бы связь, которой нет.
        var support = _panelLine is null
            ? null
            : new SupportViewModel(
                _settings!,
                checkNow: async () =>
                {
                    await _panelLine.CheckMachineAsync().ConfigureAwait(true);
                    await _panelLine.CheckAsync().ConfigureAwait(true);
                },
                returnOnline: () => _panelLine.ReturnOnline());

        if (support is not null)
        {
            // Ответ линии кнопке «Проверить настройки сейчас» ходит через окно, а
            // не через настройки: «канал ответил 404» — это не состояние машины,
            // а ответ на нажатие, и жить он должен ровно столько, сколько открыто
            // окно.
            _panelLine!.Report = support.ReportFromLine;

            // Конфигурация пришла или машину вернули в онлайн, пока окно
            // открыто, — строка «Связь» и ревизии обязаны это показать.
            _panelLine.StateChanged += support.Refresh;
        }

        AdministrationViewModel? administration = null;
        administration = new AdministrationViewModel(_settings!, _access,
            asDeal => PreviewIncomingCall(asDeal, administration?.Guard, administration?.Username))
        {
            WithdrawnPreview = () => PreviewWithdrawnCall(administration?.Guard, administration?.Username),
            Support = support,
            Updates = _updates is null ? null : new UpdatesViewModel(_updates),
            // Отчёт последнего вызова — то немногое в «Управлении», что не
            // настройка, а факт: по нему видно, сработала ли защита на живом
            // звонке, не открывая журнал.
            LastGuardReport = _incoming?.LastReport?.Summary(),

            // Ручной сброс идёт той же дорогой, что и отзыв панели: машина
            // обязана прийти в одно и то же состояние, кто бы её ни стёр.
            ResetMachine = ResetMachine,
            IsInCall = () => _panel?.IsInCall is true,
            OnConnectionChanged = () => Reconnect("учётная запись изменена в «Управлении»"),
            WentOffline = () =>
            {
                Log("правки в «Управлении» сохранены — машина в оффлайне, Spark её настроек не трогает");
                support?.Refresh();
                (_settingsWindow?.Model)?.RefreshLink();
            },
        };

        _administrationWindow = new AdministrationWindow(administration, _appearance!);

        _administrationWindow.Closed += (_, _) =>
        {
            _administrationWindow = null;

            if (support is not null && _panelLine is not null)
            {
                _panelLine.StateChanged -= support.Refresh;
            }

            // Ответ линии больше некому показывать; заодно снимается ссылка на
            // закрытое окно.
            if (_panelLine is not null)
            {
                _panelLine.Report = null;
            }

            // «Управление» закрылось — помеха ушла, и отложенная предустановка
            // может лечь. Ждала она именно этого.
            _panelLine?.HostBecameIdle();

            // Замок защёлкивается здесь, а не при выходе из приложения.
            //
            // Здесь — единственное место, куда приходят все способы закрыть
            // окно: крестик, «Сохранить», «Отменить», Alt+F4 и закрытие вместе
            // с приложением. Именно на этом оригинал однажды и споткнулся:
            // гасил режим обработчик крестика, а кнопки шли мимо него, и
            // «Управление», закрытое «Сохранить», второй раз открывалось без
            // пароля.
            _access!.Lock();

            // Запертый пароль снова запирает закреплённый формат работы.
            (_settingsWindow?.Model)?.RefreshWorkplace();

            // Клавиши могли перемениться — панель обязана показать те, что
            // сохранили, а не те, с которыми её открыли.
            SyncMacros();
        };

        _administrationWindow.Show();

        // «Управление» заменяет собой настройки, а не встаёт рядом: два окна об
        // одной машине означали бы две правды о ней.
        _settingsWindow?.Close();
    }

    /// <summary>Показывает окно входящего для проверки из «Управления».</summary>
    ///
    /// <param name="asDealCall">
    /// <c>true</c> — вызов по сделке, <c>false</c> — раздача.
    /// </param>
    ///
    /// <remarks>
    /// Тем же путём, что и боевой вызов: разбор случая, политика из настроек,
    /// то же окно. Иначе проверка показывала бы не то, что увидит оператор на
    /// живом вызове, — а ради этого её и открывают.
    ///
    /// Номер раздачи — боевой формы, а не выдуманный: добавочный колл-центра и
    /// просьба автоответа. Кнопки при этом не делают ничего: проверка кончается
    /// закрытием окна, а не звонком.
    /// </remarks>
    private void PreviewIncomingCall(bool asDealCall, IncomingCallSettings? draft = null, string? draftNumber = null)
    {
        if (_incoming is null || _settings is null)
        {
            return;
        }

        var policy = draft ?? _settings.IncomingCall;
        var own = draftNumber ?? _settings.Account.Username;
        var subject = asDealCall
            ? IncomingCallSubject.Classify(own, callerName: null, requestsAutoAnswer: false, ownNumber: own, masksMobileNumbers: policy.MasksMobileNumbers)
            : IncomingCallSubject.Classify("712", "Call_Center", requestsAutoAnswer: true, ownNumber: own, masksMobileNumbers: policy.MasksMobileNumbers);

        _incoming.Show(
            subject,
            policy.ToPolicy(),
            onAnswer: () => { },
            onDecline: () => { });
    }

    /// <summary>Проверка пометки снятой раздачи: звонит как раздача, через 1,5 с — пометка.</summary>
    private async void PreviewWithdrawnCall(IncomingCallSettings? draft, string? draftNumber)
    {
        PreviewIncomingCall(asDealCall: false, draft, draftNumber);
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        _incoming?.ShowWithdrawn(Strings.Get("IncomingWithdrawnNotice"));
    }

    /// <summary>Проводит мастер. <c>false</c> — человек отказался.</summary>
    ///
    /// <remarks>
    /// Смена языка в мастере требует перезапуска по той же причине, что и в
    /// настройках: язык берётся при старте процесса, и поменять его у уже
    /// собранных окон нельзя. Перезапуск здесь не спрашивается — человек только
    /// что сам выбрал язык на первом же экране и увидит выбранное сразу.
    /// </remarks>
    private bool RunFirstRun()
    {
        var model = new FirstRunViewModel(_settings!, _access!) { Log = Log };
        var window = new FirstRunWindow(model, _appearance!);

        if (window.ShowDialog() is not true)
        {
            return false;
        }

        if (model.LanguageChanges)
        {
            Restart();
            return false;
        }

        _appearance!.Appearance = _settings!.Appearance.Theme;
        return true;
    }

    /// <summary>
    /// Собирает архив с журналом на рабочий стол.
    /// </summary>
    ///
    /// <remarks>
    /// На рабочий стол, а не в каталог настроек: архив собирают, чтобы его
    /// отправить, и путь вида <c>%LOCALAPPDATA%</c> оператору называть нельзя —
    /// он его не найдёт. Довод тот же, по которому в оригинале нет строки с
    /// путём к файлам.
    /// </remarks>
    /// <summary>Записывает пять секунд и проигрывает их обратно.</summary>
    ///
    /// <remarks>
    /// Тракт поднимается свой, на тех же настройках, что и разговор: общий в
    /// это время может быть занят линией, а отнимать у собеседника микрофон
    /// ради проверки нельзя.
    /// </remarks>
    private async Task RunAudioSelfTestAsync(Settings.SettingsViewModel model)
    {
        if (_phone is not { } phone || phone.IsCallActive)
        {
            return;
        }

        var test = phone.SelfTest;
        var acceptsProgress = true;
        void OnProgress(string value) => Dispatcher.BeginInvoke(() =>
        {
            if (acceptsProgress)
            {
                model.ReportSelfTest(value);
            }
        });

        test.Progress += OnProgress;
        try
        {
            model.ReportSelfTestRunning(true);
            model.ReportSelfTest("готовлю тракт");

            var outcome = await test.RunAsync(phone.AudioConfiguration()).ConfigureAwait(true);

            acceptsProgress = false;
            model.ReportSelfTest(outcome.Summary);
            model.ReportRecording(test.HasRecording);
            Log($"самопроверка звука: {outcome.Summary}");
        }
        finally
        {
            acceptsProgress = false;
            test.Progress -= OnProgress;
            model.ReportSelfTestRunning(false);
        }
    }

    /// <summary>
    /// «Сохранить запись»: последняя проверка в WAV, куда укажет человек.
    /// </summary>
    ///
    /// <remarks>
    /// В имени файла — время и положение «Обработки Windows»: записи для
    /// сравнения настроек делаются подряд, и без этого их не различить.
    /// </remarks>
    private void SaveSelfTestRecording(Settings.SettingsViewModel model)
    {
        if (_phone is not { } phone || !phone.SelfTest.HasRecording)
        {
            return;
        }

        var mode = _settings?.Audio.WindowsProcessing.ToString() ?? "Auto";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Strings.Get("AudioSelfTestSaveTitle"),
            Filter = "WAV|*.wav",
            DefaultExt = ".wav",
            FileName = $"EliteSIP-{DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}-{mode}.wav",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };

        if (dialog.ShowDialog(_settingsWindow) is not true)
        {
            return;
        }

        try
        {
            phone.SelfTest.SaveLastRecording(dialog.FileName);
            model.ReportSelfTest(Strings.Format("AudioSelfTestSaved", dialog.FileName));
            Log($"самопроверка звука: запись сохранена ({mode})");
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            model.ReportSelfTest(Strings.Format("AudioSelfTestSaveFailed", error.Message));
        }
    }

    private bool _isCollectingSupportArchive;

    private void ReportConfirmedUpdate()
    {
        if (_settings is not { } settings) { return; }
        string path = Path.Combine(AppContext.BaseDirectory, "updates", UpdateReceipt.ConfirmedName);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 256) { return; }
            if (UpdateReceipt.Parse(File.ReadAllText(path)) is not { } receipt
                || receipt.OperationId == settings.Maintenance.LastReportedUpdate
                || receipt.To.ToString(3) != typeof(App).Assembly.GetName().Version?.ToString(3))
            {
                return;
            }

            ClientEventLog.Shared.Record(ClientEventLog.Kind.Update, ClientEventLog.Level.Info,
                $"Установлено {receipt.From.ToString(3)} → {receipt.To.ToString(3)}; операция {receipt.OperationId:N}");
            settings.Maintenance.LastReportedUpdate = receipt.OperationId;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log($"не удалось прочитать подтверждение установки: {error.GetType().Name}");
        }
    }

    /// <summary>
    /// Архив журналов для техподдержки: по кнопке в настройках и молча — по
    /// запросу из Spark (<see cref="PanelLineHost.BuildSupportArchive"/>).
    /// </summary>
    private Task<string> BuildSupportArchiveAsync(string destination)
    {
        var summary = $"EliteSIP {Settings.SettingsViewModel.Version}"
            + $"{Environment.NewLine}машина: {_settings?.Panel.InstallationID}"
            + $"{Environment.NewLine}добавочный: {_settings?.Account.Username}"
            + $"{Environment.NewLine}собрано: {DateTimeOffset.Now:O}"
            + $"{Environment.NewLine}ОС: {Platform.MachinePlatform.Name} ({System.Runtime.InteropServices.RuntimeInformation.OSDescription})"
            + $"{Environment.NewLine}процесс: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}"
            + $"{Environment.NewLine}журнал в файл: {_settings?.Maintenance.LogToFile}; SIP-трасса: {_settings?.Maintenance.LogsSipTrace}"
            + $"{Environment.NewLine}площадка: {_settings?.Account.Site}; АТС: {_settings?.Account.Domain}; транспорт: {_settings?.Pbx.Transport}";
        summary += $"{Environment.NewLine}регистрация: {_panel?.Registration}; отключён: {_panel?.IsOfflineByChoice}";

        return Task.Run(() => SupportArchive.MakeFromDirectory(
            Path.GetDirectoryName(AppSettings.DefaultPath)!, summary, destination, _logFile,
            new Dictionary<string, byte[]>
            {
                ["environment.txt"] = System.Text.Encoding.UTF8.GetBytes(SupportSnapshot.Capture(_settings!, includeAudioInventory: false)),
                ["network-state.txt"] = System.Text.Encoding.UTF8.GetBytes(SupportSnapshot.SavedRuntimeState(RuntimeDiagnostics.NetworkFile)),
                ["audio-state.txt"] = System.Text.Encoding.UTF8.GetBytes(SupportSnapshot.SavedRuntimeState(RuntimeDiagnostics.AudioFile)),
                ["windows-crashes.txt"] = System.Text.Encoding.UTF8.GetBytes(SupportCrashEvidence.Capture()),
                ["installer-logs.txt"] = System.Text.Encoding.UTF8.GetBytes(SupportSnapshot.InstallerLogs()),
                ["updater.log"] = System.Text.Encoding.UTF8.GetBytes(SupportSnapshot.UpdaterLog()),
                ["history-status.txt"] = System.Text.Encoding.UTF8.GetBytes(_history?.DiagnosticSummary() ?? "history: not initialized"),
            }));
    }

    private async Task CollectSupportArchiveAsync(Settings.SettingsViewModel model)
    {
        if (_isCollectingSupportArchive) { return; }
        _isCollectingSupportArchive = true;
        model.IsCollectingLogs = true;
        try
        {
            model.ReportSupport(Strings.Get("SupportLogsCollecting"), SupportArea.Logs);
            // Все файлы журнала — ротированные и текущий, от старых к новым; и с
            // общим доступом на запись: текущий держит открытым `LogFile`, и
            // обычное чтение на нём падало бы.
            Log("поддержка: сбор архива журнала");

            var destination = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                SupportArchive.SuggestedName());

            var made = await BuildSupportArchiveAsync(destination);

            model.ReportSupport(Strings.Format("SupportLogsCollected", System.IO.Path.GetFileName(made)), SupportArea.Logs);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            model.ReportSupport(Strings.Format("SupportLogsFailed", error.Message), SupportArea.Logs);
        }
        finally
        {
            _isCollectingSupportArchive = false;
            model.IsCollectingLogs = false;
        }
    }

    /// <summary>Перезапуск: новый процесс поднимается, этот закрывается.</summary>
    private System.Windows.Threading.DispatcherTimer? _audioRestartTimer;
    private bool _restarting;

    private void ScheduleAudioRestart()
    {
        if (_audioRestartTimer is not null) { return; }
        _audioRestartTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _audioRestartTimer.Tick += (_, _) =>
        {
            if (_phone?.BlocksUpdateOffer == true || _panel?.IsInCall == true ||
                _administrationWindow is { IsLoaded: true })
            {
                return;
            }

            _audioRestartTimer.Stop();
            _audioRestartTimer = null;
            if (_settings?.Panel.SelectedAudioBackend != EliteSIP.Audio.WmmeVoiceAudioEngine.ManagedBackend)
            {
                Restart();
            }
        };
        _audioRestartTimer.Start();
    }

    private void Restart()
    {
        if (_restarting || Environment.ProcessPath is not { } executable) { return; }

        try
        {
            _settings?.Save();
            var start = new System.Diagnostics.ProcessStartInfo(executable);
            start.ArgumentList.Add($"--restart-after={Environment.ProcessId}");
            if (Environment.GetCommandLineArgs().Contains("--after-setup"))
            {
                start.ArgumentList.Add("--after-setup");
            }
            using var next = System.Diagnostics.Process.Start(start);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log($"перезапуск не выполнен: {error.Message}");
            return;
        }

        _restarting = true;
        Quit();
    }

    /// <summary>Показывает панель или прячет её.</summary>
    /// <summary>
    /// Поднять связь заново после сна или переезда в другую сеть.
    /// </summary>
    ///
    /// <remarks>
    /// Молчащий софтфон и софтфон, который «сейчас переподключится», выглядят
    /// одинаково, поэтому повод пишется в журнал: разбирающему потом важно
    /// отличить переезд от отказа сервера.
    ///
    /// Здоровый транспорт сохраняем до конца разговора. Закрытый канал или
    /// смена локального маршрута до АТС требуют пересоздания соединения.
    /// </remarks>
    private void Reconnect(string reason)
    {
        if (_phone is null || _panel is null)
        {
            return;
        }

        bool routeChanged = reason == "сеть сменилась" && _phone.HasLocalRouteChanged();
        bool defer = _panel.IsInCall && !routeChanged && reason != "канал закрыт";
        ClientEventLog.Shared.NoteConnection($"Переподключение: {reason}{(defer ? "; отложено до окончания разговора" : string.Empty)}");

        if (defer)
        {
            // Отложить по-настоящему: прежде здесь было только обещание в
            // журнале, а поднимать после разговора было некому.
            _reconnectAfterCall = reason;
            Log($"{reason}: связь поднимется после разговора");
            return;
        }

        if (_panel.IsOfflineByChoice)
        {
            // «Не беспокоить» — это выбор человека, и событие системы его не
            // отменяет.
            return;
        }

        _reconnectAfterCall = null;
        if (routeChanged)
        {
            Log("Изменился локальный маршрут до АТС: пересоздаём SIP-транспорт");
        }

        Log($"{reason}: поднимаем регистрацию заново");
        _ = _phone.ConnectAsync(ReconnectStatus(reason));
    }

    /// <summary>
    /// Что написать на панели, пока регистрация поднимается заново, — по
    /// поводу. Оператору важно отличить «сеть сменилась, сейчас вернусь» от
    /// «меняю номер», а журнальная строка повода для панели длинна.
    /// </summary>
    private static string ReconnectStatus(string reason) => reason switch
    {
        "сеть сменилась" or "исправление сети" or "канал закрыт" => "StatusFixingNetwork",
        "смена профиля" or "учётная запись изменена в «Управлении»" => "StatusSwitchingNumber",
        _ => "StatusReconnecting",
    };

    /// <summary>Показать панель и поднять её наверх.</summary>
    ///
    /// <remarks>
    /// Зовётся, когда по ярлыку щёлкнули второй раз: человек хотел открыть
    /// софтфон, и открыть ему надо именно панель, а не ещё одну копию
    /// приложения. Свёрнутое окно при этом разворачивается — иначе «открылось»
    /// означало бы мигание кнопки в панели задач.
    /// </remarks>
    private void ShowPanel()
    {
        if (_panelWindow is null)
        {
            return;
        }

        RestoreWindow(_panelWindow);
    }

    private static void RestoreWindow(Window window)
    {
        if (!window.IsVisible) { window.Show(); }
        if (window.WindowState == WindowState.Minimized) { window.WindowState = WindowState.Normal; }
        window.Activate();
    }

    private void TogglePanel()
    {
        if (_panelWindow is null)
        {
            return;
        }

        // Показанная из области уведомлений панель обязана оказаться сверху:
        // без этого она поднимается за тем окном, из которого её позвали, и
        // выглядит не открывшейся.
        if (PanelToggle.Toggle(_panelWindow)) { Mark("панель"); }
    }

    /// <summary>
    /// Уйти с дороги установщика.
    /// </summary>
    ///
    /// <remarks>
    /// Тем же выходом, что и по кнопке: снятие регистрации, предел ожидания и
    /// закрытие — всё это одинаково нужно и уходящему на обед, и уходящему под
    /// установщик. Своя копия этих трёх шагов разошлась бы с общей на первой же
    /// правке — а разница здесь означает регистрацию, оставленную на сервере.
    /// </remarks>
    private void PrepareForUpdateRestart()
    {
        ClientEventLog.Shared.NoteShutdown("установка обновления");
        Quit();
    }

    /// <summary>
    /// Полная чистка машины по подписанному отзыву.
    /// </summary>
    ///
    /// <remarks>
    /// Порядок здесь значим целиком, и каждый шаг стоит там, где стоит:
    ///
    /// <list type="number">
    ///   <item><description>снимаем регистрацию и закрываем базу истории —
    ///   иначе стирать придётся занятые файлы;</description></item>
    ///   <item><description>стираем файлы;</description></item>
    ///   <item><description>запускаем себя заново и выходим.</description></item>
    /// </list>
    ///
    /// Перезапуск, а не просто выход: машина обязана вернуться в состояние сразу
    /// после установки, а это состояние встречает человека мастером. Оставшееся
    /// закрытым приложение выглядело бы как падение, и первое, что сделал бы
    /// сотрудник, — запустил бы его снова, ничего не поняв.
    ///
    /// Чистка идёт <b>после</b> того, как всё закрылось, ещё и потому, что
    /// настройки пишутся на каждую правку: стёртый до отключения телефона файл
    /// успел бы возродиться от первого же изменения состояния линии.
    /// </remarks>
    private void ResetMachine()
    {
        ClientEventLog.Shared.NoteShutdown("сброс машины");
        _runtimeDiagnostics?.Dispose();
        _runtimeDiagnostics = null;
        _settings?.DisableWrites();
        try
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath)!, AppSettings.ResetMarkerName), "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            EarlyLog($"отметка сброса не сохранена: {error.GetType().Name}");
        }
        _updates?.Dispose();
        _updates = null;

        _panelLine?.Dispose();
        _panelLine = null;

        _phone?.Dispose();
        _phone = null;

        _history?.Dispose();
        _history = null;

        // Журнал держит файл открытым — закрыть до чистки, иначе он её
        // переживёт.
        _logFile?.Dispose();
        _logFile = null;

        // Журнал машины для Spark — тоже: иначе его буфер в памяти записал бы
        // файл обратно после чистки.
        ClientEventLog.Shared.Forget();

        var failures = MachineReset.Wipe();
        if (failures.Count > 0)
        {
            // Записать это в журнал нельзя — его только что стёрли, и он же в
            // списке несдавшихся. Остаётся системный журнал: он переживает
            // чистку по построению.
            Record(new IOException(
                "чистка по отзыву не убрала: " + string.Join(", ", failures)));
        }

        if (Environment.ProcessPath is { } executable)
        {
            using var restarted = System.Diagnostics.Process.Start(executable);
        }

        Quit();
    }

    /// <summary>Выход. Единственное место, откуда приложение завершают.</summary>
    private void Quit()
    {
        // Подпись для Spark: снятие регистрации при выходе — не сбой. Причина,
        // названная раньше (обновление), главнее.
        Log("выход через Quit");
        ClientEventLog.Shared.NoteShutdown("выход из приложения");
        LeaveTheAir(TimeSpan.FromSeconds(2));
        ClientEventLog.Shared.FinishSession();
        ClientEventLog.Shared.Dispose();

        if (_panelWindow is not null)
        {
            _panelWindow.AllowsClosing = true;
        }

        Shutdown();
    }

    /// <summary>
    /// Снять регистрацию перед уходом — и не ждать этого вечно.
    /// </summary>
    ///
    /// <remarks>
    /// <b>Зачем вообще ждать.</b> Брошенная регистрация живёт на сервере до
    /// конца своего срока — по умолчанию две минуты. Всё это время Asterisk
    /// считает рабочее место на связи и раздаёт ему вызовы, которые никто не
    /// снимет: для конторы, где вызовы — это лиды, конец смены превращается в
    /// две минуты потерянных звонков.
    ///
    /// <b>Почему нельзя просто <c>Wait()</c>.</b> Снятие регистрации
    /// возвращается в поток интерфейса (<c>ConfigureAwait(true)</c>), а
    /// <c>Wait()</c> этот самый поток и блокирует — получилось бы взаимное
    /// ожидание, которое разрешается только по сроку. Поэтому очередь
    /// диспетчера продолжает работать: <see cref="DispatcherFrame"/> крутится,
    /// пока задача не кончится или не выйдет время.
    ///
    /// <b>Срок обязателен.</b> Сюда приходят с выключением Windows, где система
    /// ждёт нас считанные секунды и убивает не дождавшись. Лучше уйти без
    /// снятия, чем быть убитым посреди него.
    /// </remarks>
    private void LeaveTheAir(TimeSpan limit)
    {
        if (_phone is null)
        {
            return;
        }

        var leaving = _phone.DisconnectAsync();
        if (leaving.IsCompleted)
        {
            return;
        }

        DispatcherFrame frame = new();

        _ = leaving.ContinueWith(
            _ => frame.Continue = false,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.FromCurrentSynchronizationContext());

        DispatcherTimer deadline = new(limit, DispatcherPriority.Send, (_, _) => frame.Continue = false, Dispatcher);
        deadline.Start();

        Dispatcher.PushFrame(frame);
        deadline.Stop();
    }

    /// <summary>Переносит клавиши из настроек в панель.</summary>
    private void SyncMacros()
    {
        if (_panel is null || _settings is null)
        {
            return;
        }

        _panel.Macros.Clear();
        foreach (var macro in _settings.Dtmf.Macros)
        {
            _panel.Macros.Add(new MacroViewModel(macro.Title, macro.Sequence));
        }

        _panel.MacroColumns = _settings.Dtmf.MacroColumns;
        _panel.MacroHeight = _settings.Dtmf.MacroHeightIsManual
            ? _settings.Dtmf.MacroHeight
            : DtmfSettings.DefaultMacroHeight;
    }

    /// <summary>Открывает историю — или поднимает уже открытую.</summary>
    private void ShowHistory()
    {
        if (_historyWindow is { IsLoaded: true })
        {
            RestoreWindow(_historyWindow);
            return;
        }

        // Срез читается при создании окна, а не при каждом его показе: список,
        // перечитанный поверх уже разложенных строк, уводил бы прокрутку.
        var model = new CallHistoryViewModel(
            _history!,
            _settings!.Account.ProfileId,
            _settings.Account.Username,
            _settings.IncomingCall.MasksMobileNumbers,

            // Срок хранения спрашивается у настроек каждый раз, а не берётся
            // копией: администратор мог сменить его, пока окно было закрыто.
            () => _settings.History.MaximumAgeInDays, PhoneService.ProfileLabel(_settings) ?? "");

        _historyWindow = new CallHistoryWindow(model, _appearance!);

        // Перезвонить — дело панели: там поле набора, там же и разрешение
        // звонить. История только говорит, какой номер выбрали.
        _historyWindow.RedialRequested += number => _panel!.DialedNumber = number;
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        _historyWindow.Show();
    }

    private static void OfferProfileRecoveryArchive()
    {
        if (MessageBox.Show("Не удалось прочитать или восстановить профиль. Сохранить архив для поддержки?",
            "EliteSIP", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var save = new Microsoft.Win32.SaveFileDialog
        {
            FileName = SupportArchive.SuggestedName(),
            Filter = "ZIP (*.zip)|*.zip",
        };
        if (save.ShowDialog() != true) { return; }
        try
        {
            SupportArchive.MakeFromDirectory(Path.GetDirectoryName(AppSettings.DefaultPath)!,
                "EliteSIP: профиль недоступен", save.FileName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(error.Message, "EliteSIP", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _responsiveness?.Dispose();
        ClientEventLog.Shared.FinishSession();
        Dispose();
        _logFile?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Пишет строку в журнал рядом с настройками.</summary>
    ///
    /// <remarks>
    /// Журнал технический и не переводится: его сравнивают между машинами и
    /// прикладывают к обращению в поддержку. Пишет `EliteSIP.Diagnostics.LogFile`:
    /// фоновая очередь, ротация, маскирование секретов.
    /// </remarks>
    /// <summary>
    /// Строка журнала до чтения настроек — выход при запуске и ожидание
    /// установщика. Пишется всегда: знать о них важнее, чем уважить
    /// выключенный журнал, а случаются они редко.
    /// </summary>
    private static void EarlyLog(string message)
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(AppSettings.DefaultPath)!;
            System.IO.Directory.CreateDirectory(directory);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(directory, "elitesip.log"),
                DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)
                    + " " + message + Environment.NewLine);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            // Журнал не пишется — запуску это не мешает.
        }
    }

    private LogFile? _logFile;

    private void Log(string message)
    {
        if (_settings?.Maintenance.LogToFile is not true)
        {
            return;
        }

        // Через очередь `LogFile`, а не открытием файла на каждую строку: до
        // 0.1.59 каждая строка открывала, дописывала и закрывала файл прямо в
        // потоке окна — на старом диске это заметные миллисекунды на каждый
        // keep-alive, — а сам файл рос без предела (26 МБ за две недели на машине
        // разработки). Теперь запись фоновая, файл ротируется по 4 МБ, хранятся
        // пять последних не старше двух недель, пароли маскируются.
        // Пишут несколько потоков (сигнализация, звук, окно) — заводится атомарно.
        if (Volatile.Read(ref _logFile) is not { } log)
        {
            var fresh = new LogFile(new LogFile.Settings(
                System.IO.Path.GetDirectoryName(AppSettings.DefaultPath)!));
            log = Interlocked.CompareExchange(ref _logFile, fresh, null) ?? fresh;
            if (!ReferenceEquals(log, fresh))
            {
                fresh.Dispose();
            }
        }

        log.Write(message, "i");
    }

    /// <summary>Кладёт падение рядом с настройками — там же, где журнал.</summary>
    /// <param name="failure">Что случилось.</param>
    /// <param name="survived">
    /// Пережито ли. <c>null</c> — источник не позволяет выбирать (фоновый поток,
    /// финализатор), и строка про исход не пишется.
    /// </param>
    private static void Record(Exception failure, bool? survived = null)
    {
        try { ClientEventLog.Shared.NoteCrash(failure, survived is true); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
        try
        {
            var outcome = survived switch
            {
                true => " — пережито, софтфон работает дальше",
                false => " — софтфон закрывается",
                null => string.Empty,
            };

            var directory = System.IO.Path.GetDirectoryName(AppSettings.DefaultPath)!;
            System.IO.Directory.CreateDirectory(directory);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(directory, "crash.log"),
                DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) + outcome
                    + Environment.NewLine + failure + Environment.NewLine + Environment.NewLine);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            // Записать не удалось — падать второй раз из-за этого незачем.
        }
    }

    public void Dispose()
    {
        _responsiveness?.Dispose();
        _background?.Dispose();
        _background = null;
        _appearance?.Dispose();
        _appearance = null;

        _runtimeDiagnostics?.Dispose();
        _runtimeDiagnostics = null;
        _networkWatch?.Dispose();
        _networkWatch = null;

        _instance?.Dispose();
        _instance = null;

        // База закрывается явно: у хранилища свой поток, и незакрытое оно
        // держит файл после выхода — следующий запуск встречает занятый.
        _history?.Dispose();
        _history = null;

        _tray?.Dispose();
        _tray = null;

        _sleepPolicyTimer?.Stop();
        _audioGraphMonitor?.Dispose();
        _callGuardProcesses?.Dispose();
        _sleepGuard?.Dispose();
        _sleepGuard = null;

        _panelLine?.Dispose();
        _panelLine = null;

        _phone?.Dispose();
        _incoming?.Dispose();
        _phone = null;
        GC.SuppressFinalize(this);
    }
}
