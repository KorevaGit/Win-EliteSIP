using System.Windows.Media;
using System.Windows.Controls.Primitives;
using EliteSIP.App.Resources;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace EliteSIP.App.Panel;

/// <summary>Панель софтфона — единственное окно, которое оператор видит весь день.</summary>
///
/// <remarks>
/// Главное правило, из которого выведено всё остальное: **нижняя полоса
/// неподвижна**. Кнопка завершения обязана оказываться под курсором в одном и
/// том же месте независимо от того, появилась ли вторая линия, потеряна ли
/// регистрация, открыто ли поле перевода и сколько у сотрудника макросов.
/// </remarks>
public partial class PanelWindow : Window
{
    private readonly DispatcherTimer _clock;
    private readonly DispatcherTimer _microphoneMeter;
    private double _bottomEdge;
    private Rect? _userBoundsBeforeMove;

    public PanelWindow(PanelViewModel model)
    {
        InitializeComponent();
        // Windows 11 умеет красить штатную рамку; Windows 10 использует
        // заголовок из шаблона, чтобы фон оставался цельным.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            ClearValue(TemplateProperty);
            WindowStyle = WindowStyle.SingleBorderWindow;
        }
        Model = model;
        DataContext = model;
        UpdateRows();
        TransferPopup.CustomPopupPlacementCallback = BelowKey(TransferPopup);
        ConfirmPopup.CustomPopupPlacementCallback = BelowKey(ConfirmPopup);
        ProfileUpdatePopup.CustomPopupPlacementCallback = PlaceUpdateAboveProfile;

        // Такт разговора: ровно раз в секунду и только пока панель на экране.
        // `DispatcherTimer`, а не таймер из пула, потому что он толкает
        // привязки — а те живут в потоке интерфейса.
        //
        // Точность здесь не нужна и вредна: таймер на 100 мс ради ровной смены
        // цифры будил бы процесс десять раз в секунду весь рабочий день.
        _clock = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromSeconds(1),
        };

        _clock.Tick += (_, _) => Model.Tick();
        _microphoneMeter = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _microphoneMeter.Tick += (_, _) => CallMicrophoneMeter.Level = ReadMicrophoneLevel?.Invoke() ?? 0;
        CallMicrophoneMeter.IsVisibleChanged += (_, _) => UpdateMicrophoneMeter();
        StateChanged += (_, _) => { UpdateMicrophoneMeter(); RefreshUpdateOffer(); };
        IsVisibleChanged += (_, _) => RefreshUpdateOffer();
        Activated += (_, _) => RefreshUpdateOffer();
        Deactivated += (_, _) => RefreshUpdateOffer();
    }

    public PanelViewModel Model { get; }
    internal Func<double>? ReadMicrophoneLevel { get; init; }

    private void UpdateMicrophoneMeter()
    {
        if (CallMicrophoneMeter.IsVisible && WindowState != WindowState.Minimized && ReadMicrophoneLevel is not null)
        {
            _microphoneMeter.Start();
            return;
        }

        _microphoneMeter.Stop();
        CallMicrophoneMeter.Level = 0;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        SizeToContent = SizeToContent.Manual;
        if (WindowState is WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void OnCaptionCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Где панель стояла в прошлый раз и куда её вернуть.
    /// </summary>
    ///
    /// <remarks>
    /// Ставится приложением, потому что настройки — его дело, а не окна. Пустое
    /// значение означает первый запуск: тогда окно встаёт посреди экрана, как и
    /// было.
    /// </remarks>
    public Func<(double Left, double Top)?>? RestorePlacement { get; init; }

    /// <summary>Куда панель переехала. Зовётся при закрытии.</summary>
    public Action<double, double>? SavePlacement { get; init; }

    /// <summary>До какого размера панель растянули в прошлый раз.</summary>
    public Func<(double Width, double Height)?>? RestoreSize { get; init; }

    /// <summary>Новый размер после растягивания мышью.</summary>
    public Action<double, double>? SaveSize { get; init; }

    /// <summary>Ширина содержимого, на которой панель свёрстана. Всё шире — масштаб.</summary>
    private double _baseFrameWidth;

    /// <summary>Идёт ли растягивание мышью прямо сейчас.</summary>
    private bool _isUserSizing;

    /// <summary>Самый крупный масштаб.</summary>
    ///
    /// <remarks>
    /// С 0.1.60 — единица: масштаба больше нет. Окно растягивают ради горячих
    /// клавиш (29 сентября 2026, владелец), а масштаб растил всё сразу — поле
    /// номера, кнопки управления, «Позвонить», — и на экране ноутбука клавиш
    /// от этого не прибавлялось, зато окно уходило за край. Теперь лишняя
    /// ширина и высота достаются только сетке клавиш. Механизм оставлен: он
    /// же делает чёткой разметку при масштабе единица.
    /// </remarks>
    private const double MaximumZoom = 1.0;

    /// <summary>Высота содержимого без масштаба и растяжения.</summary>
    private double _baseContentHeight;

    /// <summary>Рабочая область монитора, на котором стоит панель, в точках WPF.</summary>
    ///
    /// <remarks>
    /// Своего монитора, а не основного: панель часто стоит на втором экране,
    /// рядом с CRM, и мерить её по основному значит уводить её за чужой край.
    /// </remarks>
    private Rect WorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = NativeMethods.MonitorFromWindow(handle, NativeMethods.MonitorDefaultToNearest);
        var info = new NativeMethods.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>() };

        if (monitor == 0 || !NativeMethods.GetMonitorInfo(monitor, ref info)
            || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target)
        {
            return SystemParameters.WorkArea;
        }

        // Пиксели монитора — в точки WPF: на экране со 150 % это разные числа.
        var fromDevice = target.TransformFromDevice;
        var topLeft = fromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
        var bottomRight = fromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));

        return new Rect(topLeft, bottomRight);
    }

    /// <summary>Возвращает панель в пределы монитора, если растягивание вывело её за край.</summary>
    private void KeepOnScreen()
    {
        var work = WorkArea();

        if (Top + ActualHeight > work.Bottom)
        {
            Top = Math.Max(work.Top, work.Bottom - ActualHeight);
        }

        if (Top < work.Top)
        {
            Top = work.Top;
        }

        _bottomEdge = Top + ActualHeight;
    }

    private static class NativeMethods
    {
        internal const uint MonitorDefaultToNearest = 2;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern nint MonitorFromWindow(nint window, uint flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Theme.MaximizedWindowBounds.Attach(this);

        // Исходная ширина содержимого — та, что была бы при 270 точках окна:
        // на ней панель свёрстана. Считается от настоящей ширины за вычетом
        // рамок, а не задаётся числом: рамки у Windows 10 и 11 разные.
        //
        _baseFrameWidth = Frame.ActualWidth > 0
            ? Frame.ActualWidth - (ActualWidth - MinWidth)
            : 254;
        ApplyZoom();
        UpdateMinimumHeight();

        if (RestoreSize?.Invoke() is { } size && size.Width >= MinWidth)
        {
            SizeToContent = SizeToContent.Manual;
            Width = size.Width;
            Height = Math.Max(size.Height, MinHeight);
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
            Height = InitialHeight(MinHeight, Math.Min(MaxHeight, WorkArea().Height));
        }

        // Содержимое меняет высоту само — вторая линия, поле перевода, число
        // макросов. Растянутому окну нельзя стать меньше того, что в нём
        // лежит, иначе нижняя кнопка уедет за край.
        //
        // Только по тем свойствам, что меняют раскладку: таймер разговора
        // трогает модель каждую секунду, и перемер на каждый такт — это
        // пересборка разметки панели весь рабочий день.
        Model.PropertyChanged += (_, change) =>
        {
            // Перевод не удался — окно с номером возвращается; разговор
            // кончился — спрашивать об удержании и конференции уже не о чем.
            if (change.PropertyName is nameof(PanelViewModel.IsTransferring))
            {
                ReopenTransferPopup();
            }
            if (change.PropertyName is nameof(PanelViewModel.IsInCall) && !Model.IsInCall)
            {
                _confirmed = null;
                CloseConfirm();
                Model.CancelTransferEntry();
            }
            if ((change.PropertyName is nameof(PanelViewModel.IsInCall) or nameof(PanelViewModel.IsTransferEntryVisible))
                && !Model.IsInCall && !Model.IsTransferEntryVisible)
            {
                Dispatcher.BeginInvoke(() => DialedNumberField.Focus(), DispatcherPriority.Input);
            }
            if (change.PropertyName is nameof(PanelViewModel.IsTransferEntryVisible)
                or nameof(PanelViewModel.HasMacros)
                or nameof(PanelViewModel.ShowsVolume)
                or nameof(PanelViewModel.MacroColumns)
                or nameof(PanelViewModel.MacroHeight)
                or nameof(PanelViewModel.IsInCall)
                or nameof(PanelViewModel.Trouble))
            {
                Dispatcher.BeginInvoke(Relayout, DispatcherPriority.Loaded);
            }
        };

        // Число клавиш меняет число рядов, а `HasMacros` при этом может и не
        // измениться: предустановка на двенадцать клавиш вместо шести.
        Model.Macros.CollectionChanged += (_, _) =>
            Dispatcher.BeginInvoke(Relayout, DispatcherPriority.Loaded);

        Restore();

        // Сохранённый размер мог прийти с большего монитора или другого
        // масштаба экрана — панель обязана встать целиком.
        if (SizeToContent is SizeToContent.Manual)
        {
            KeepOnScreen();
        }

        // Место запоминается по концу перетаскивания, а не по каждому шагу
        // мыши: настройки пишутся на каждую правку, и запись на каждый пиксель
        // означала бы сотню записей на один перенос окна.
        //
        // Автоматическая раскладка не считается выбором пользователя.
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(OnMessage);
        }

        _bottomEdge = Top + ActualHeight;
        Model.Lines.CollectionChanged += OnCallLinesChanged;
        UpdateCallClock();
    }

    private void OnCallLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => UpdateCallClock();

    private void UpdateCallClock()
    {
        if (Model.Lines.Count == 0) { _clock.Stop(); }
        else { _clock.Start(); }
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_ENTERSIZEMOVE = 0x0231;
        const int WM_EXITSIZEMOVE = 0x0232;

        if (message == WM_ENTERSIZEMOVE)
        {
            _userBoundsBeforeMove = new Rect(Left, Top, ActualWidth, ActualHeight);
            _isUserSizing = true;

            // Раз окно тянут руками, его размер задаёт рука, а не содержимое.
            // Пока `SizeToContent` оставался `Height`, любой перемер разметки
            // посреди перетаскивания возвращал высоту к содержимому — окно
            // «сбрасывалось» под мышью (0.1.60 на живой машине).
            if (SizeToContent is not SizeToContent.Manual)
            {
                var (width, height) = (ActualWidth, ActualHeight);
                SizeToContent = SizeToContent.Manual;
                Width = width;
                Height = height;
            }
        }

        if (message == WM_EXITSIZEMOVE)
        {
            _isUserSizing = false;
            var before = _userBoundsBeforeMove;
            _userBoundsBeforeMove = null;
            if (WindowState is not WindowState.Normal || before is null) { return 0; }
            UpdateMinimumHeight();

            // Выросшее окно могло уйти за нижний край. Новый низ — тот, что
            // получился в пределах экрана.
            KeepOnScreen();

            if (Math.Abs(before.Value.X - Left) >= 0.5 || Math.Abs(before.Value.Y - Top) >= 0.5)
            {
                SavePlacement?.Invoke(Left, Top);
            }

            if (Math.Abs(before.Value.Width - ActualWidth) >= 0.5 || Math.Abs(before.Value.Height - ActualHeight) >= 0.5)
            {
                SaveSize?.Invoke(Width, Height);
            }
        }

        return 0;
    }

    /// <summary>Масштаб по ширине: всё содержимое увеличивается равномерно.</summary>
    ///
    /// <remarks>
    /// Через <c>LayoutTransform</c>, а не через пересчёт размеров: содержимое
    /// раскладывается на исходной ширине и увеличивается целиком — кегль,
    /// значки и поля вместе. Пересчёт каждого числа означал бы десятки мест, в
    /// которых растянутая панель разойдётся с исходной.
    ///
    /// Высота при этом решается отдельно: лишняя, сверх нужной содержимому при
    /// этом масштабе, уходит рядам со звёздочкой — макросам и кнопкам.
    /// </remarks>
    private void ApplyZoom()
    {
        if (_baseFrameWidth <= 0)
        {
            return;
        }

        var zoom = Math.Clamp(Frame.ActualWidth / _baseFrameWidth, 1, MaximumZoom);

        // Масштаб растит и высоту, и дальше высоты экрана ему расти некуда:
        // иначе растянутая вширь панель уводит «Позвонить» под панель задач.
        var work = WorkArea();
        var chrome = ActualHeight - Frame.ActualHeight;
        if (_baseContentHeight > 0 && chrome > 0)
        {
            zoom = Math.Max(1, Math.Min(zoom, (work.Height - chrome) / _baseContentHeight));
        }

        if (Math.Abs(Zoom.ScaleX - zoom) < 0.001)
        {
            return;
        }

        Zoom.ScaleX = zoom;
        Zoom.ScaleY = zoom;

        // Чёткость увеличенного.
        //
        // Панель свёрстана под экранную сетку: текст в режиме `Display`
        // подгоняется под пиксели исходного кегля, а края элементов
        // округляются до целых точек. Под увеличением то и другое тянется как
        // готовая картинка — привязанные к сетке буквы и однопиксельные края
        // рассыпались на ступеньки, что и было видно в 0.1.47.
        //
        // В увеличенном окне текст считается в режиме `Ideal` — по контурам
        // шрифта на итоговом размере, — и округление снимается: пиксель
        // исходной сетки больше не существует, и держаться за него незачем.
        // В исходном размере всё остаётся как было — там экранная сетка и
        // даёт самый чёткий мелкий текст.
        var zoomed = zoom > 1.001;
        TextOptions.SetTextFormattingMode(
            Root, zoomed ? TextFormattingMode.Ideal : TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(
            Root, zoomed ? TextRenderingMode.Grayscale : TextRenderingMode.Auto);
        Root.UseLayoutRounding = !zoomed;
        Root.SnapsToDevicePixels = !zoomed;

        UpdateMinimumHeight();
    }

    /// <summary>Меньше содержимого окну становиться нельзя.</summary>
    private void UpdateMinimumHeight()
    {
        if (!IsLoaded && _baseFrameWidth <= 0)
        {
            return;
        }

        // Посреди перетаскивания не трогать: смена предела клавиш — это
        // перемер всей панели на каждый шаг мыши. Пересчёт — по отпусканию.
        if (_isUserSizing)
        {
            return;
        }

        // Сколько содержимому нужно без растяжения — замер на бесконечной
        // высоте при нынешней ширине. Ряды со звёздочкой при таком замере
        // берут свой минимум, то есть ровно исходную высоту панели, а масштаб
        // в замер уже входит: у элемента с `LayoutTransform` желаемый размер
        // — размер после преобразования.
        var width = Frame.ActualWidth > 0 ? Frame.ActualWidth : _baseFrameWidth;

        // Сначала — без предела: на большем мониторе клавиши возвращаются к
        // высоте из настроек.
        Model.MacroHeightLimit = double.PositiveInfinity;
        var content = MeasureContent(width);

        // Рамка и полоса заголовка — всё, что вне содержимого.
        var chrome = ActualHeight - Frame.ActualHeight;
        if (chrome <= 0 || double.IsNaN(chrome))
        {
            _baseContentHeight = content / Zoom.ScaleY;
            Root.InvalidateMeasure();
            return;
        }

        // Выше экрана окну быть нельзя. Не влезает — убавляется высота клавиш,
        // а не срезается низ: «Позвонить» и «Завершить» обязаны оставаться на
        // экране при любом числе клавиш (0.1.58: двенадцать клавиш в два ряда
        // уводили окно верхом за край).
        var room = WorkArea().Height - chrome;
        var rows = MacroRows();
        if (FitMacroHeight(content, room, rows, Zoom.ScaleY, Model.MacroHeight) is { } limit)
        {
            Model.MacroHeightLimit = limit;
            content = MeasureContent(width);
        }

        _baseContentHeight = content / Zoom.ScaleY;

        // Следующий проход разметки обязан перемерить по-настоящему, а не
        // взять замер на бесконечной высоте.
        Root.InvalidateMeasure();

        MinHeight = Math.Ceiling(Math.Min(content, room) + chrome);
        MaxHeight = Math.Max(MinHeight, room + chrome);
    }

    /// <summary>Ниже этого клавиша перестаёт быть мишенью для мыши.</summary>
    internal const double MinimumMacroHeight = 30;

    internal const double DefaultPanelHeight = 467;

    internal static double InitialHeight(double content, double room) =>
        Math.Min(Math.Max(DefaultPanelHeight, content), room);

    /// <summary>
    /// Высота клавиши, при которой содержимое влезает в экран; <c>null</c> —
    /// влезает и так.
    /// </summary>
    ///
    /// <param name="content">Высота содержимого в точках экрана, с масштабом.</param>
    /// <param name="room">Сколько высоты у содержимого на мониторе.</param>
    /// <param name="rows">Рядов клавиш.</param>
    /// <param name="zoom">Масштаб панели: клавиша задана в точках до него.</param>
    /// <param name="macroHeight">Высота клавиши из настроек.</param>
    internal static double? FitMacroHeight(double content, double room, int rows, double zoom, double macroHeight)
    {
        if (content <= room || rows <= 0 || zoom <= 0)
        {
            return null;
        }

        var excess = (content - room) / zoom;
        return Math.Max(MinimumMacroHeight, macroHeight - Math.Ceiling(excess / rows));
    }

    /// <summary>
    /// Сколько содержимому нужно без растяжения — замер на бесконечной высоте
    /// при нынешней ширине.
    /// </summary>
    private double MeasureContent(double width)
    {
        Root.Measure(new Size(width, double.PositiveInfinity));
        return Root.DesiredSize.Height;
    }

    /// <summary>Рядов в видимой сетке клавиш; 0 — сетки не видно.</summary>
    private int MacroRows()
    {
        if (!Model.HasMacros)
        {
            return 0;
        }

        var columns = Math.Max(1, Model.MacroColumns);
        return (Model.Macros.Count + columns - 1) / columns;
    }

    protected override void OnClosed(EventArgs e)
    {
        Model.Lines.CollectionChanged -= OnCallLinesChanged;
        _clock.Stop();
        _microphoneMeter.Stop();

        base.OnClosed(e);
    }

    /// <summary>
    /// Возвращает панель туда, где её оставили.
    /// </summary>
    ///
    /// <remarks>
    /// <b>С проверкой, что это место ещё существует.</b> Панель, оставленная на
    /// втором мониторе, после его отключения оказалась бы за краем рабочего
    /// стола — то есть невидимой, притом что приложение считает её показанной.
    /// Не поместилась — встаёт у правого верхнего края основного экрана.
    /// </remarks>
    private void Restore()
    {
        var visible = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);

        // Требуется, чтобы на экране оказался весь заголовок с кнопками, а не
        // уголок окна: панель, у которой видны две точки, не перетащить мышью.
        if (RestorePlacement?.Invoke() is { } placement
            && visible.Contains(new Rect(placement.Left, placement.Top, ActualWidth, ActualHeight)))
        {
            Left = placement.Left;
            Top = placement.Top;
            return;
        }

        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - Math.Max(Width, ActualWidth) - 14);
        Top = work.Top;
    }

    /// <summary>Enter в поле номера звонит.</summary>
    private void OnDialedNumberKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not System.Windows.Input.Key.Enter)
        {
            return;
        }

        // Через ту же команду, что и кнопка: у неё уже есть все проверки —
        // пустой номер, отсутствие регистрации, идущий разговор.
        if (Model.CallOrHangUp?.CanExecute(null) is true)
        {
            Model.CallOrHangUp.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Звук нажатия на каждую набранную цифру.</summary>
    ///
    /// <remarks>
    /// По вводу текста, а не по нажатию клавиши: так звучит и цифра с верхнего
    /// ряда, и с цифрового блока, и вставка не звучит пачкой.
    /// </remarks>
    private void OnDialedNumberTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        if (e.Text.Length == 1)
        {
            Model.KeyPressed?.Invoke(e.Text[0]);
        }
    }

    /// <summary>Держит нижний край окна на месте, когда середина меняет высоту.</summary>
    ///
    /// <remarks>
    /// Это то место, где Windows расходится с macOS, и разойтись ей есть на чём.
    /// Начало координат окна на macOS — левый нижний угол, поэтому выросшее
    /// окно там раздаётся вверх само, и правило «низ не двигается» соблюдается
    /// без единой строки кода. На Windows начало — левый верхний, и окно растёт
    /// вниз: открытое поле перевода уводило бы кнопку «Завершить» на 70 точек
    /// вниз ровно в тот момент, когда до неё тянутся не глядя.
    ///
    /// Поэтому верхний край сдвигается на разницу высот. Считается это от
    /// запомненного низа, а не «текущий Top минус дельта»: округления
    /// накапливались бы, и за день окно уползало бы вверх по точке за
    /// перевод.
    /// </remarks>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);

        if (sizeInfo.WidthChanged)
        {
            ApplyZoom();
        }

        // Пока оператор тянет окно мышью, край двигает он сам: удержание низа
        // здесь дёргало бы окно навстречу его руке.
        if (_isUserSizing)
        {
            return;
        }

        if (!sizeInfo.HeightChanged || _bottomEdge <= 0)
        {
            return;
        }

        // Свёрнутое и развёрнутое окно двигать нельзя: у первого координаты
        // ничего не значат, у второго их задаёт система.
        if (WindowState is not WindowState.Normal)
        {
            return;
        }

        // Низ держится только за содержимым — поле перевода, вторая линия.
        // Высоту ручного окна меняет не содержимое, а Windows: восстановление
        // после «Развернуть», двойной щелчок по верхней или нижней грани
        // (растянуть на всю высоту экрана). Удержание низа в этих случаях
        // сдвигало окно на разницу высот — за верх экрана, и с каждым
        // «Развернуть — Восстановить» всё дальше (0.1.63 на живой машине).
        if (SizeToContent is SizeToContent.Manual)
        {
            _bottomEdge = Top + sizeInfo.NewSize.Height;
            return;
        }

        Top = _bottomEdge - sizeInfo.NewSize.Height;
        KeepOnScreen();
    }

    private Version? _profileUpdateVersion;

    internal Action? InstallUpdate { get; set; }
    internal Action? DismissUpdate { get; set; }

    internal void SetUpdateOffer(Version? version)
    {
        _profileUpdateVersion = version;
        if (version is not null)
        {
            ProfileUpdateVersion.Text = version.ToString(3);
            System.Windows.Automation.AutomationProperties.SetName(ProfileUpdateVersion,
                Strings.Format("UpdateBubbleVersion", ProfileUpdateVersion.Text));
        }
        RefreshUpdateOffer();
    }

    private CustomPopupPlacement[] PlaceUpdateAboveProfile(Size popup, Size target, Point offset)
    {
        double x = (target.Width - popup.Width) / 2;
        if (Content is FrameworkElement root && root.ActualWidth >= popup.Width)
        {
            double left = ProfilePill.TranslatePoint(default, root).X;
            x = Math.Clamp(x, -left, root.ActualWidth - left - popup.Width);
        }

        // Компенсируем сдвиг у края: кончик остаётся над центром пилюли.
        ProfileUpdateArrow.Margin = new Thickness(
            Math.Max(0, target.Width / 2 - x - 8 - ProfileUpdateArrow.Width / 2), -1, 0, 0);
        return [new CustomPopupPlacement(new Point(x, -popup.Height), PopupPrimaryAxis.Horizontal)];
    }

    private void RefreshUpdateOffer() => ProfileUpdatePopup.IsOpen =
        _profileUpdateVersion is not null && IsVisible && IsActive && WindowState != WindowState.Minimized;

    private void OnInstallProfileUpdate(object sender, RoutedEventArgs e) => InstallUpdate?.Invoke();

    private void OnDismissProfileUpdate(object sender, RoutedEventArgs e) => DismissUpdate?.Invoke();

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        // Вернулись из развёрнутого или свёрнутого — положение задала система,
        // и держать надо новый низ, а не тот, что был до разворота. Позже, а не
        // сразу: размер и место восстановленного окна приходят следующими
        // сообщениями.
        if (WindowState is WindowState.Normal)
        {
            Dispatcher.BeginInvoke(() =>
            {
                KeepOnScreen();
                _bottomEdge = Top + ActualHeight;
            }, DispatcherPriority.Loaded);
        }
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);

        // Всплывающие окна — свои окна Windows и за панелью сами не едут.
        CloseConfirm();
        if (TransferPopup.IsOpen)
        {
            TransferPopup.HorizontalOffset += 0.01;
            TransferPopup.HorizontalOffset -= 0.01;
        }

        // Окно передвинули мышью — значит, новый низ и есть тот, который надо
        // держать. Без этого панель, оттащенная в угол экрана, прыгала бы
        // обратно к прежнему низу при первом же изменении высоты.
        if (WindowState is WindowState.Normal && IsLoaded)
        {
            _bottomEdge = Top + ActualHeight;
        }
    }

    /// <summary>Закрытие панели прячет её в область уведомлений, а не гасит.</summary>
    ///
    /// <remarks>
    /// Софтфон, закрытый крестиком, обязан продолжать принимать звонки:
    /// оператор закрывает панель, чтобы она не мешала, а не чтобы перестать
    /// быть на линии. Выход живёт в меню значка — единственном месте, откуда
    /// его видно при спрятанной панели.
    ///
    /// Своих кнопок окна у панели больше нет — полоса заголовка системная, — и
    /// это место стало единственным, где закрытие перехватывается. Раньше их
    /// было два: свой крестик и вот эта проверка, и совпадали они только
    /// потому, что делали одно и то же руками.
    /// </remarks>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);

        // Крестик в полосе заголовка, Alt+F4 и «Закрыть» из панели задач —
        // теперь один и тот же путь.
        if (!AllowsClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    /// <summary>Разрешено ли окну закрыться по-настоящему. Ставит выход.</summary>
    public bool AllowsClosing { get; set; }

    private void OnClearNumberClick(object sender, RoutedEventArgs e)
        => Model.DialedNumber = string.Empty;

    /// <summary>Раскрывает меню профиля под капсулой.</summary>
    ///
    /// <remarks>
    /// Руками, а не само: меню, привязанное к кнопке через
    /// <c>ContextMenu</c>, WPF открывает по правому щелчку — так устроено
    /// контекстное меню. Здесь же оно не контекстное, а выпадающее: открывать
    /// его обязан обычный щелчок, тот же, каким открываются все прочие списки
    /// в приложении.
    ///
    /// Место назначается тут же: без <c>PlacementTarget</c> меню встаёт под
    /// курсором, то есть каждый раз в новом месте, а список под кнопкой обязан
    /// открываться под кнопкой.
    /// </remarks>
    /// <summary>
    /// Капсула профиля — не шире 60 % строки состояния.
    /// </summary>
    ///
    /// <remarks>
    /// Колонка капсулы растёт по содержимому, и длинная подпись профиля
    /// («ТестиковичАСУС») выталкивала шестерёнку настроек за край панели.
    /// Предел относительный: панель растягивают, и абсолютное число было бы
    /// либо тесным на широкой, либо бесполезным на узкой. Остальное место — слоту
    /// беды и шестерёнке, которые не должны исчезать никогда.
    /// </remarks>
    private void OnStatusRowSizeChanged(object sender, SizeChangedEventArgs e)
        => ProfilePill.MaxWidth = Math.Max(120, e.NewSize.Width * 0.6);

    private void OnProfileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button pill || pill.ContextMenu is not { } menu)
        {
            return;
        }

        menu.PlacementTarget = pill;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.HorizontalOffset = -8;
        menu.VerticalOffset = -4;

        // Данные меню берёт у кнопки: всплывающее живёт вне дерева окна, и
        // `DataContext` туда сам не доходит.
        menu.DataContext = DataContext;
        FillProfiles(menu);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Строки профилей в меню капсулы.
    /// </summary>
    ///
    /// <remarks>
    /// Профиль один — остаётся прежняя строка «номер · подпись» с галочкой
    /// «на линии». Несколько (номера сотрудника из Spark) — каждый своей
    /// строкой, активный с галочкой; щелчок по другому переключает и
    /// перерегистрирует. Строки собираются заново при каждом открытии:
    /// список меняется конфигурацией из Spark, пока меню закрыто.
    /// </remarks>
    private void FillProfiles(System.Windows.Controls.ContextMenu menu)
    {
        foreach (var stale in menu.Items.OfType<System.Windows.Controls.MenuItem>()
                     .Where(item => Equals(item.Tag, "profile")).ToList())
        {
            menu.Items.Remove(stale);
        }

        var single = menu.Items.OfType<System.Windows.Controls.MenuItem>()
            .FirstOrDefault(item => Equals(item.Tag, "single-profile"));

        var choices = Model.ReadProfiles?.Invoke() ?? [];
        var many = choices.Count > 1;

        if (single is not null)
        {
            single.Visibility = many ? Visibility.Collapsed : Visibility.Visible;
        }

        if (!many)
        {
            return;
        }

        for (var i = 0; i < choices.Count; i++)
        {
            var choice = choices[i];
            var item = new System.Windows.Controls.MenuItem
            {
                Header = Theme.Emoji.Block(choice.Title),
                IsChecked = choice.IsActive,
                Tag = "profile",
            };

            item.Click += (_, _) =>
            {
                if (!choice.IsActive)
                {
                    Model.SwitchProfile?.Invoke(choice.ProfileId);
                }
            };

            menu.Items.Insert(i, item);
        }
    }

    /// <summary>Сменился состав середины: строки, предел окна и его высота.</summary>
    private void Relayout()
    {
        UpdateRows();
        UpdateMinimumHeight();

        // Вернули ползунки или макросы — окно вырастает под них, а не прячет
        // клавиши под сеткой.
        if (SizeToContent is SizeToContent.Manual && WindowState is WindowState.Normal && Height < MinHeight)
        {
            Height = MinHeight;
        }
    }

    /// <summary>
    /// Высоты строк середины.
    /// </summary>
    ///
    /// <remarks>
    /// Растягивание с ноября 2026, как на Linux: с макросами всё лишнее — им,
    /// громкость и клавиши своей высоты; без макросов — поровну фреймам
    /// громкости. Поле номера (72), клавиши-значки (40) и «Позвонить» (62)
    /// постоянной высоты. Без ползунков их строки схлопываются, а в ряду
    /// клавиш появляется четвёртая — микрофон.
    /// </remarks>
    private void UpdateRows()
    {
        var macros = Model.HasMacros;
        var volume = Model.ShowsVolume;
        var keys = Middle.RowDefinitions[2];
        var grid = Middle.RowDefinitions[4];

        keys.Height = macros || !volume ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        grid.Height = macros ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        grid.MinHeight = macros ? Model.MacroGridMinHeight : 0;

        var rows = ControlKeys.RowDefinitions;
        for (var index = 0; index < 4; index++)
        {
            var gap = index % 2 == 1;
            rows[index].MinHeight = volume && !gap ? 72 : 0;
            rows[index].Height = !volume ? new GridLength(0)
                : gap ? new GridLength(8)
                : macros ? new GridLength(72)
                : new GridLength(1, GridUnitType.Star);
        }

        var columns = KeysRow.ColumnDefinitions;
        columns[5].Width = new GridLength(volume ? 0 : 8);
        columns[6].Width = volume ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        Macros.Visibility = macros ? Visibility.Visible : Visibility.Collapsed;
        MacroGap.Visibility = macros ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTransferClick(object sender, RoutedEventArgs e)
    {
        Model.ShowTransferEntry();
        TransferKey.SetCurrentValue(ToggleButton.IsCheckedProperty, Model.IsTransferEntryVisible);

        // Поле открывается ради ввода, значит и курсор в нём. Без этого
        // оператор жмёт «Перевести», начинает набирать и обнаруживает, что
        // цифры уходят в поле набора.
        Dispatcher.BeginInvoke(() => TransferField.Focus(), DispatcherPriority.Input);
    }

    private void OnCancelTransferClick(object sender, RoutedEventArgs e)
        => Model.CancelTransferEntry();

    /// <summary>Окно перевода закрыли щелчком мимо — перевод отменён.</summary>
    ///
    /// <remarks>
    /// Но не уходом в другую программу: номер перевода оператор подсматривает в
    /// CRM, и набранное обязано дождаться его возвращения. Не отменяется и
    /// идущий перевод: неудачный вернёт окно с тем же номером. Решение
    /// откладывается на такт: окно теряет активность после закрытия всплывающего.
    /// </remarks>
    private void OnTransferPopupClosed(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() =>
        {
            if (Model.IsTransferEntryVisible && !Model.IsTransferring && IsActive)
            {
                Model.CancelTransferEntry();
            }
        }, DispatcherPriority.Input);

    /// <summary>Вернуть окно перевода, которое закрылось, пока ввод ещё идёт.</summary>
    private void ReopenTransferPopup()
    {
        if (!Model.IsTransferEntryVisible || Model.IsTransferring || TransferPopup.IsOpen || !IsActive)
        {
            return;
        }

        TransferPopup.SetCurrentValue(Popup.IsOpenProperty, true);
        Dispatcher.BeginInvoke(() => TransferField.Focus(), DispatcherPriority.Input);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        ReopenTransferPopup();
    }

    /// <summary>
    /// Ушли в другую программу — всплывающие окна прячутся: они поверх всего и
    /// закрывали бы CRM. Набранный номер перевода остаётся и вернётся с панелью.
    /// </summary>
    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        CloseConfirm();
        TransferPopup.SetCurrentValue(Popup.IsOpenProperty, false);
    }

    /// <summary>
    /// Щелчок по панели мимо всплывающего окна закрывает его — и сам проходит
    /// дальше: «Завершить», другая клавиша срабатывают с первого нажатия.
    /// Щелчки внутри всплывающего окна сюда не доходят: у него своё окно.
    /// </summary>
    protected override void OnPreviewMouseDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        CloseConfirm();
        if (TransferPopup.IsOpen && !Model.IsTransferring)
        {
            Model.CancelTransferEntry();
        }
    }

    /// <summary>
    /// Стрелка — точно под серединой своей клавиши, как у macOS, даже когда
    /// Windows сдвинула окно от края экрана; встало над клавишей — стрелка снизу.
    /// </summary>
    private static Theme.Icon? FindIcon(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Theme.Icon { IsVisible: true } icon) { return icon; }
            if (FindIcon(child) is { } nested) { return nested; }
        }

        return null;
    }

    private void OnBubbleOpened(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() =>
        {
            if (sender is not Popup { Child: FrameworkElement bubble, PlacementTarget: FrameworkElement key } popup
                || !bubble.IsLoaded || !key.IsLoaded || PresentationSource.FromVisual(key) is not { CompositionTarget: { } target })
            {
                return;
            }

            var (up, down) = ReferenceEquals(popup, TransferPopup)
                ? (TransferArrowUp, TransferArrowDown)
                : (ConfirmArrowUp, ConfirmArrowDown);
            var fromDevice = target.TransformFromDevice;
            // По значку внутри клавиши: стрелка указывает на него.
            var mark = FindIcon(key) is { ActualWidth: > 0 } icon ? (FrameworkElement)icon : key;
            var keyCenter = fromDevice.Transform(mark.PointToScreen(new Point(mark.ActualWidth / 2, 0)));
            keyCenter.Y = fromDevice.Transform(key.PointToScreen(new Point(0, 0))).Y;
            var keyTop = keyCenter.Y;
            var origin = fromDevice.Transform(bubble.PointToScreen(new Point(0, 0)));
            var below = origin.Y >= keyTop;
            up.Visibility = below ? Visibility.Visible : Visibility.Collapsed;
            down.Visibility = below ? Visibility.Collapsed : Visibility.Visible;
            var left = Math.Clamp(keyCenter.X - origin.X - 8, 12, Math.Max(12, bubble.ActualWidth - 28));
            up.Margin = new Thickness(left, 0, 0, -1);
            down.Margin = new Thickness(left, -1, 0, 0);
        }, DispatcherPriority.Loaded);

    private void OnTransferFieldKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Escape)
        {
            Model.CancelTransferEntry();
            e.Handled = true;
        }
        else if (e.Key is System.Windows.Input.Key.Enter && Model.HasTransferNumber && Model.Transfer?.CanExecute(null) is true)
        {
            Model.Transfer.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Что сделать по «Да» во всплывающем подтверждении.</summary>
    private Action? _confirmed;

    /// <summary>Клавиша, о которой спрашивают: подсвечена, пока окно открыто.</summary>
    private ToggleButton? _asking;

    /// <summary>
    /// Спросить подтверждение над клавишами. Клавиша подсвечивается, а в окне
    /// стоит её значок — иначе непонятно, к чему вопрос.
    /// </summary>
    private void Confirm(ToggleButton key, string glyph, string question, string action, Action confirmed)
    {
        ConfirmIcon.Glyph = glyph;
        ConfirmText.Text = question;
        ConfirmActionText.Text = action;
        // Вопрос о другой клавише снимает подсветку с прежней.
        CloseConfirm();
        _confirmed = confirmed;
        _asking = key;
        key.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        ConfirmPopup.PlacementTarget = key;
        ConfirmPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => ConfirmAction.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Enter — действие, Esc — отмена, как у вопросов macOS.</summary>
    private void OnConfirmPopupKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Escape)
        {
            CloseConfirm();
            e.Handled = true;
        }
        else if (e.Key is System.Windows.Input.Key.Enter)
        {
            OnConfirmClick(sender, e);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Всплывающее окно — под клавишей, по центру: стрелка смотрит на неё.
    /// Не влезает снизу — Windows сама переставит его на запасное место над ней.
    /// </summary>
    private static CustomPopupPlacementCallback BelowKey(Popup owner) => (popup, target, _) =>
    {
        // Размеры здесь в пикселях экрана, поля окна — в точках WPF.
        var scale = owner.PlacementTarget is FrameworkElement { ActualWidth: > 0 } key ? target.Width / key.ActualWidth : 1;
        var x = (target.Width - popup.Width) / 2;
        return
        [
            new(new Point(x, target.Height - 2 * scale), PopupPrimaryAxis.Horizontal),
            new(new Point(x, -popup.Height + 14 * scale), PopupPrimaryAxis.Horizontal),
        ];
    };

    /// <summary>
    /// Закрыть вопрос и снять подсветку с его клавиши — сразу, а не по
    /// <c>Closed</c>: с анимацией тот приходит позже щелчка по соседней
    /// клавише и гасил бы уже её, оставляя прежнюю подсвеченной.
    /// </summary>
    private void CloseConfirm()
    {
        ConfirmPopup.IsOpen = false;
        _asking?.SetCurrentValue(ToggleButton.IsCheckedProperty,
            ReferenceEquals(_asking, HoldKey) ? Model.IsOnHold : Model.IsConferenceStarted);
        _asking = null;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var confirmed = _confirmed;
        _confirmed = null;
        CloseConfirm();
        confirmed?.Invoke();
    }

    private void OnConfirmCancelClick(object sender, RoutedEventArgs e) => CloseConfirm();

    /// <summary>Удержание — с подтверждением; снять удержание — сразу.</summary>
    private void OnHoldClick(object sender, RoutedEventArgs e)
    {
        HoldKey.SetCurrentValue(ToggleButton.IsCheckedProperty, Model.IsOnHold);
        if (Model.IsOnHold)
        {
            Model.ToggleHold?.Execute(null);
            return;
        }

        Confirm(HoldKey, "pause.fill", Strings.Get("PanelConfirmHold"), Strings.Get("PanelConfirmHoldAction"),
            () => Model.ToggleHold?.Execute(null));
    }

    private void OnConferenceClick(object sender, RoutedEventArgs e)
    {
        ConferenceKey.SetCurrentValue(ToggleButton.IsCheckedProperty, Model.IsConferenceStarted);
        Confirm(ConferenceKey, "person.3.fill", Strings.Get("PanelConfirmConference"), Strings.Get("PanelConfirmConferenceAction"),
            () => Model.StartConference?.Execute(null));
    }

    /// <summary>Громкость микрофона, к которой вернуться после выключения.</summary>
    private double _gainBeforeMute = 1;

    /// <summary>
    /// «Микрофон»: выключить — и ползунок уходит в ноль, как у «Собеседника»;
    /// включить — прежняя громкость. Иначе по ползунку не видно, выключен ли
    /// микрофон.
    /// </summary>
    private void OnMicrophoneClick(object sender, RoutedEventArgs e)
    {
        var audio = Model.Audio;
        if (!Model.IsMicrophoneMuted)
        {
            if (audio.MicrophoneGain > 0.001) { _gainBeforeMute = audio.MicrophoneGain; }
            Model.ToggleMicrophone?.Execute(null);
            if (Model.IsMicrophoneMuted && audio.GainIsAdjustable) { audio.MicrophoneGain = 0; }
        }
        else
        {
            Model.ToggleMicrophone?.Execute(null);
            if (!Model.IsMicrophoneMuted && audio.MicrophoneGain <= 0.001) { audio.MicrophoneGain = _gainBeforeMute > 0.001 ? _gainBeforeMute : 1; }
        }

        if (sender is ToggleButton key)
        {
            key.SetCurrentValue(ToggleButton.IsCheckedProperty, Model.IsMicrophoneMuted);
        }
    }

    /// <summary>Громкость собеседника, к которой вернуть звук после выключения.</summary>
    private double _peerVolumeBeforeMute = 1;

    /// <summary>«Собеседник»: звук в ноль — и обратно к прежней громкости.</summary>
    private void OnPeerMuteClick(object sender, RoutedEventArgs e)
    {
        var audio = Model.Audio;
        if (audio.PlaybackVolume > 0.001)
        {
            _peerVolumeBeforeMute = audio.PlaybackVolume;
            audio.PlaybackVolume = 0;
        }
        else
        {
            audio.PlaybackVolume = _peerVolumeBeforeMute > 0.001 ? _peerVolumeBeforeMute : 1;
        }

        PeerMuteKey.SetCurrentValue(ToggleButton.IsCheckedProperty, audio.PlaybackVolume <= 0.001);
    }
}
