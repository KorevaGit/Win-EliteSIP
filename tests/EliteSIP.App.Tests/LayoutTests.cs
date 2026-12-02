using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EliteSIP.AdminAccess;
using EliteSIP.App.FirstRun;
using EliteSIP.App.Panel;
using EliteSIP.App.Settings;
using EliteSIP.App.Theme;

namespace EliteSIP.App.Tests;

/// <summary>
/// Разметка окон: влезает ли содержимое в размер, который ему дан.
/// </summary>
///
/// <remarks>
/// Заведено после 0.1.58–0.1.59: срезанные шаги мастера и клавиши панели,
/// уводившие окно за край экрана, находил только живой прогон. `Grid` молча
/// отдаёт содержимому меньше, чем оно просит, и по разметке этого не видно.
/// </remarks>
public sealed class LayoutTests
{
    [Theory]
    [InlineData(Appearance.Light, false)]
    [InlineData(Appearance.Dark, false)]
    [InlineData(Appearance.Light, true)]
    [InlineData(Appearance.Dark, true)]
    public void Входящий_вызов_вмещает_длинное_имя_и_сохраняет_порядок_действий(Appearance theme, bool guarded) => WpfHost.Run(() =>
    {
        WpfHost.UseTheme(theme);
        var subject = EliteSIP.App.Incoming.IncomingCallSubject.Classify("172", "Отдел сопровождения корпоративных клиентов", false, "176", true);
        var challenge = guarded ? new EliteSIP.CallGuard.CallGuardChallenge { Targets = ['1', '2', '3', '4', '5', '6', '7', '8', '9'], Answer = '7' } : EliteSIP.CallGuard.CallGuardChallenge.Unguarded;
        var model = new EliteSIP.App.Incoming.IncomingCallViewModel(subject, challenge, guarded, (_, _) => { }, () => { });
        var window = new EliteSIP.App.Incoming.IncomingCallWindow(model);
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(window.Width - 2, double.PositiveInfinity));
        root.Arrange(new Rect(new Point(), root.DesiredSize));
        root.UpdateLayout();
        var name = (TextBlock)window.FindName("CallerHeadline");
        Assert.InRange(name.ActualHeight, 55, 60);
        var answer = (Button)window.FindName("AnswerButton");
        var decline = (Button)window.FindName("DeclineButton");
        if (!guarded)
        {
            Assert.InRange(answer.ActualHeight, 49, 51);
            Assert.True(answer.TranslatePoint(new Point(), root).X < decline.TranslatePoint(new Point(), root).X);
        }
        else
        {
            var targets = Descendants(root).OfType<EliteSIP.App.Incoming.GuardedAnswerButton>().Where(button => button.Content is string { Length: 1 }).ToArray();
            Assert.Equal(9, targets.Length);
            Assert.All(targets, button => Assert.True(button.ActualWidth >= 24));
        }
    });

    [Fact]
    public void Время_справа_внизу_а_номер_и_состояние_под_именем() => WpfHost.Run(() =>
    {
        var model = new PanelViewModel();
        var line = new CallLineViewModel { SecondaryNumber = "172", Title = "Очень длинное название собеседника", IsActive = true, ConnectedAt = DateTimeOffset.Now.AddSeconds(-34) };
        model.Lines.Add(line);
        model.ActiveLine = line;
        var window = new PanelWindow(model);
        var root = WpfHost.Layout(window, 324, 700);
        var title = (TextBlock)window.FindName("CallTitleLabel");
        var duration = (FrameworkElement)window.FindName("CallDuration");
        var status = (TextBlock)window.FindName("CallStatusLabel");
        var number = (FrameworkElement)window.FindName("CallNumberPart");
        var header = (FrameworkElement)window.FindName("CallHeader");
        var titleBox = title.TransformToAncestor(root).TransformBounds(new Rect(title.RenderSize));
        var durationBox = duration.TransformToAncestor(root).TransformBounds(new Rect(duration.RenderSize));
        var headerBox = header.TransformToAncestor(root).TransformBounds(new Rect(header.RenderSize));
        Assert.True(durationBox.Top >= titleBox.Bottom - 1);
        Assert.InRange(headerBox.Right - durationBox.Right, 0, 1);
        var statusBox = status.TransformToAncestor(root).TransformBounds(new Rect(status.RenderSize));
        var numberBox = number.TransformToAncestor(root).TransformBounds(new Rect(number.RenderSize));
        Assert.InRange(statusBox.Left - numberBox.Right, -1, 1);
        Assert.True(durationBox.Height < 30);
        var meter = (LevelMeter)window.FindName("CallMicrophoneMeter");
        meter.Level = 0.6;
        Assert.Equal(Visibility.Visible, meter.Visibility);
        Assert.True(meter.ActualWidth > 0);
        Assert.True(meter.TransformToAncestor(root).TransformBounds(new Rect(meter.RenderSize)).Right <= durationBox.Left);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(324, 700, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);

        // Без номера состояние встаёт на его место у левого края.
        line.SecondaryNumber = string.Empty;
        root.UpdateLayout();
        Assert.InRange(status.TransformToAncestor(root).TransformBounds(new Rect(status.RenderSize)).Left - titleBox.Left, -1, 1);
    });

    [Fact]
    public void Громкость_на_панели_высотой_с_поле_номера_и_клавиши_значки_постоянной_высоты() => WpfHost.Run(() =>
    {
        var window = new PanelWindow(new PanelViewModel());
        WpfHost.Layout(window, 324, 700);
        Assert.True(((FrameworkElement)window.FindName("PeerVolumeFrame")).ActualHeight >= 72);
        Assert.True(((FrameworkElement)window.FindName("MicrophoneVolumeFrame")).ActualHeight >= 72);
        Assert.Equal(40, ((FrameworkElement)window.FindName("HoldKey")).ActualHeight);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("MicrophoneKey")).Visibility);
    });

    [Fact]
    public void Без_ползунков_микрофон_становится_четвёртой_клавишей() => WpfHost.Run(() =>
    {
        var model = new PanelViewModel { ShowsVolume = false };
        var window = new PanelWindow(model);
        WpfHost.Layout(window, 324, 700);
        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("PeerVolumeFrame")).Visibility);
        var microphone = (FrameworkElement)window.FindName("MicrophoneKey");
        var hold = (FrameworkElement)window.FindName("HoldKey");
        Assert.Equal(Visibility.Visible, microphone.Visibility);
        Assert.Equal(40, hold.ActualHeight);
        Assert.InRange(microphone.ActualWidth - hold.ActualWidth, -1, 1);
    });

    [Fact]
    public void Ползунок_громкости_прилипает_к_100_и_колесо_шагает_по_5() 
    {
        Assert.Equal(1, VolumeSlider.Stick(1.05));
        Assert.Equal(1.2, VolumeSlider.Stick(1.2));
        Assert.Equal(1.05, VolumeSlider.Wheel(1, 120, 0, 2), 6);
        Assert.Equal(0, VolumeSlider.Wheel(0.02, -120, 0, 2), 6);
        Assert.Equal(2, VolumeSlider.Wheel(2, 120, 0, 2), 6);
    }

    [Fact]
    public void Отключённый_профиль_показывает_только_подпись_без_номера_и_точки() => WpfHost.Run(() =>
    {
        var window = new PanelWindow(new PanelViewModel { StatusTitle = "176", StatusLabel = "Офис", IsOfflineByChoice = true });
        WpfHost.Layout(window, 324, 600);
        Assert.Equal(Visibility.Visible, ((TextBlock)window.FindName("OfflineProfileLabel")).Visibility);
        Assert.Equal(Visibility.Collapsed, ((Grid)window.FindName("OnlineProfileIdentity")).Visibility);
    });

    [Theory]
    [InlineData(Appearance.Dark)]
    [InlineData(Appearance.Light)]
    public void Меню_профиля_отображает_подпись_через_Emoji_без_разделителя(Appearance theme) => WpfHost.Run(() =>
    {
        WpfHost.UseTheme(theme);
        var model = new PanelViewModel { StatusTitle = "176", StatusLabel = "Апатия 🎶 🧹 📢" };
        var window = new PanelWindow(model);
        var menu = ((Button)window.FindName("ProfilePill")).ContextMenu!;
        menu.DataContext = model;
        menu.ApplyTemplate();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        Assert.True(menu.DesiredSize.Width >= 190);
        Assert.Empty(menu.Items.OfType<Separator>());
        var header = Assert.IsType<TextBlock>(menu.Items.OfType<MenuItem>().First().Header);
        Assert.Equal(model.ProfileMenuTitle, Emoji.GetText(header));
    });

    [Theory]
    [InlineData(Appearance.Dark)]
    [InlineData(Appearance.Light)]
    public void Заголовок_панели_загружается_и_содержимое_доходит_до_нижней_рамки(Appearance theme) => WpfHost.Run(() =>
    {
        WpfHost.UseTheme(theme);
        var window = new PanelWindow(new PanelViewModel());
        Assert.True(window.ApplyTemplate());
        var chrome = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        chrome.Measure(new Size(400, 1000));
        chrome.Arrange(new Rect(0, 0, 400, 1000));
        chrome.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bounds = content.TransformToAncestor(chrome).TransformBounds(new Rect(content.RenderSize));
        Assert.InRange(chrome.ActualHeight - bounds.Bottom, 0, 1.5);
    });

    // Клиентская область мастера на Windows 10 при 100 %: окно 560 × 440 без
    // рамок по 8 точек и заголовка в 31.
    private const double WizardClientWidth = 560 - 2;
    private const double WizardClientHeight = 440 - 34;

    public static TheoryData<FirstRunStep, Appearance> Steps()
    {
        var data = new TheoryData<FirstRunStep, Appearance>();
        foreach (var step in Enum.GetValues<FirstRunStep>())
        {
            data.Add(step, Appearance.Light);
            data.Add(step, Appearance.Dark);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Шаг_мастера_помещается_без_прокрутки(FirstRunStep step, Appearance theme) => WpfHost.Run(() =>
    {
        WpfHost.UseTheme(theme);
        using var model = new FirstRunViewModel(new AppSettings(), new AdminAccessState());
        WpfHost.SetPrivate(model, nameof(FirstRunViewModel.Step), step);

        var window = new FirstRunWindow(model, null!);
        var root = WpfHost.Layout(window, WizardClientWidth, WizardClientHeight);
        var content = (Grid)window.FindName("StepContent");
        var steps = (Grid)content.Children[0];
        var shownStep = steps.Children.OfType<System.Windows.Controls.Panel>().First(panel => panel.Visibility == Visibility.Visible);
        var parts = string.Join(", ", shownStep.Children.OfType<FrameworkElement>().Select(child => $"{child.GetType().Name}:{child.ActualHeight:0}"));
        shownStep.Measure(new Size(content.ActualWidth, double.PositiveInfinity));
        Assert.True(shownStep.DesiredSize.Height <= content.ActualHeight + 0.5,
            $"шаг {step} требует {shownStep.DesiredSize.Height:0}, доступно {content.ActualHeight:0}: {parts}");
    });

    [Theory]
    [InlineData(FirstRunStep.Welcome)]
    [InlineData(FirstRunStep.Appearance)]
    [InlineData(FirstRunStep.Finale)]
    public void Шаги_мастера_начинаются_на_одном_уровне(FirstRunStep step) => WpfHost.Run(() =>
    {
        using var model = new FirstRunViewModel(new AppSettings(), new AdminAccessState());
        WpfHost.SetPrivate(model, nameof(FirstRunViewModel.Step), step);

        var window = new FirstRunWindow(model, null!);
        var root = WpfHost.Layout(window, WizardClientWidth, WizardClientHeight);
        var content = (Grid)window.FindName("StepContent");
        var shown = ((Grid)content.Children[0]).Children.OfType<System.Windows.Controls.Panel>()
            .First(panel => panel.Visibility == Visibility.Visible);
        var top = shown.TranslatePoint(default, content).Y;
        Assert.InRange(top, 0, 1);
        Assert.Equal(560, window.Width);
        Assert.Equal(440, window.Height);
    });

    [Fact]
    public void Предел_клавиш_не_трогается_когда_всё_влезает()
        => Assert.Null(PanelWindow.FitMacroHeight(content: 700, room: 900, rows: 6, zoom: 1, macroHeight: 60));

    [Fact]
    public void Двенадцать_клавиш_в_два_ряда_ужимаются_до_экрана()
    {
        // 0.1.58: шесть рядов по 60 при масштабе 1.2 — содержимое 1100 на
        // экране, где ему доступно 980.
        var limit = PanelWindow.FitMacroHeight(content: 1100, room: 980, rows: 6, zoom: 1.2, macroHeight: 60);

        Assert.NotNull(limit);

        // Шесть рядов отдают по (1100 - 980) / 1.2 / 6 ≈ 16,7 точки.
        Assert.Equal(43, limit.Value);
    }

    [Fact]
    public void Клавиша_не_становится_ниже_предела()
    {
        var limit = PanelWindow.FitMacroHeight(content: 3000, room: 600, rows: 10, zoom: 1, macroHeight: 60);

        Assert.Equal(PanelWindow.MinimumMacroHeight, limit);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(44)]
    [InlineData(34)]
    public void Подпись_клавиши_не_вылезает_за_клавишу(double limit) => WpfHost.Run(() =>
    {
        var model = new PanelViewModel { MacroColumns = 2, MacroHeight = 60, MacroHeightLimit = limit };
        foreach (var title in Titles)
        {
            model.Macros.Add(new MacroViewModel(title, "1"));
        }

        var window = new PanelWindow(model);
        var root = WpfHost.Layout(window, 254, double.PositiveInfinity);

        var boxes = Descendants(root).OfType<ShrinkBox>().Where(box => box.ActualHeight > 0).ToList();
        Assert.NotEmpty(boxes);

        foreach (var box in boxes)
        {
            var key = Ancestor<Button>(box);
            var text = (TextBlock)box.Child;
            Assert.True(text.DesiredSize.Height <= key.ActualHeight,
                $"«{text.Text}»: подпись {text.DesiredSize.Height:0} при клавише {key.ActualHeight:0}");
            Assert.True(key.ActualHeight <= limit + 0.5,
                $"«{text.Text}»: клавиша {key.ActualHeight:0} выше предела {limit}");
        }
    });

    private static (double Key, double Bottom, double Controls, double Font) MeasurePanel(double height, bool withMacros)
    {
        var model = new PanelViewModel { MacroColumns = 2, MacroHeight = 44 };
        if (withMacros)
        {
            foreach (var title in Titles)
            {
                model.Macros.Add(new MacroViewModel(title, "1"));
            }
        }

        var window = new PanelWindow(model);
        var root = (Grid)((Border)WpfHost.Layout(window, 300, height)).Child;
        var middle = root.Children.OfType<Grid>().Single(grid => Grid.GetRow(grid) == 2);
        var controls = middle.RowDefinitions[2].ActualHeight;
        var bottom = root.RowDefinitions[4].ActualHeight;

        var box = Descendants(root).OfType<ShrinkBox>().FirstOrDefault(item => item.ActualHeight > 0);
        if (box is null)
        {
            return (0, bottom, controls, 0);
        }

        var key = Ancestor<Button>(box);
        var text = (TextBlock)box.Child;
        Assert.True(text.DesiredSize.Height <= key.ActualHeight, $"подпись {text.DesiredSize.Height:0} при клавише {key.ActualHeight:0}");
        Assert.True(key.ActualHeight >= 44 - 0.5, $"клавиша срезана до {key.ActualHeight:0}");
        return (key.ActualHeight, bottom, controls, text.FontSize);
    }

    [Fact]
    public void Растянутое_окно_сохраняет_компактное_управление_и_отдаёт_высоту_клавишам() => WpfHost.Run(() =>
    {
        var natural = MeasurePanel(double.PositiveInfinity, withMacros: true);
        var tall = MeasurePanel(1000, withMacros: true);

        // Громкость 72 + 8 + 72, зазор 8 и клавиши-значки 40: с макросами
        // постоянной высоты, растягивание целиком — макросам.
        Assert.Equal(200, natural.Controls, 0.5);
        Assert.Equal(200, tall.Controls, 0.5);
        Assert.True(tall.Key > natural.Key + 20, $"клавиша {natural.Key:0} → {tall.Key:0}");
        Assert.InRange(tall.Font, 10.8, 18);
        Assert.Equal(natural.Bottom, tall.Bottom, 0.5);
    });

    [Fact]
    public void Окно_минимальной_высоты_не_срезает_клавиши() => WpfHost.Run(() =>
    {
        // Высота ровно по содержимому, но заданная числом — как у окна,
        // которое растянули и сжали обратно до упора.
        var model = new PanelViewModel { MacroColumns = 2, MacroHeight = 44 };
        foreach (var title in Titles)
        {
            model.Macros.Add(new MacroViewModel(title, "1"));
        }

        var frame = (Border)WpfHost.Layout(new PanelWindow(model), 300, double.PositiveInfinity);
        var natural = frame.DesiredSize.Height;

        var tight = MeasurePanel(natural, withMacros: true);
        Assert.Equal(200, tight.Controls, 0.5);
    });

    [Fact]
    public void Без_клавиш_растягивание_целиком_уходит_кнопкам_управления() => WpfHost.Run(() =>
    {
        var natural = MeasurePanel(double.PositiveInfinity, withMacros: false);
        var tall = MeasurePanel(700, withMacros: false);

        Assert.True(tall.Controls > natural.Controls + 200, $"управление {natural.Controls:0} → {tall.Controls:0}");
        Assert.Equal(natural.Bottom, tall.Bottom, 0.5);
    });
    [Fact]
    public void Пробный_замер_окна_сохраняет_спокойный_кегль_макросов() => WpfHost.Run(() =>
    {
        // Окно после растягивания мерит содержимое на бесконечной высоте, чтобы
        // узнать свой нижний предел. В 0.1.64 этот замер возвращал подписям
        // исходный кегль: они росли под мышью и съёживались по отпусканию.
        var model = new PanelViewModel { MacroColumns = 2, MacroHeight = 44 };
        foreach (var title in Titles)
        {
            model.Macros.Add(new MacroViewModel(title, "1"));
        }

        var frame = (Border)WpfHost.Layout(new PanelWindow(model), 300, 1000);
        var text = (TextBlock)Descendants(frame).OfType<ShrinkBox>().First(box => box.ActualHeight > 0).Child;
        var grown = text.FontSize;

        frame.Measure(new Size(300, double.PositiveInfinity));
        frame.InvalidateMeasure();
        frame.Measure(new Size(300, 1000));
        frame.Arrange(new Rect(0, 0, 300, 1000));
        frame.UpdateLayout();

        Assert.InRange(grown, 10.8, 18);
        Assert.Equal(grown, text.FontSize, 0.5);
    });

    private static readonly string[] Titles =
    [
        "Квартиры 8+", "Квартиры 8+ ТОП", "Квартиры 15 +", "Квартиры 15 + ТОП",
        "Кв и дома 25 +", "Квартиры и дома 45+", "Участки СБ остальные",
        "Квартиры и дома 100+", "Вернуть клиента", "Кнопка для промаха",
    ];

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private static T Ancestor<T>(DependencyObject child) where T : DependencyObject
    {
        var current = VisualTreeHelper.GetParent(child);
        while (current is not T)
        {
            current = VisualTreeHelper.GetParent(current);
        }

        return (T)current;
    }
}
