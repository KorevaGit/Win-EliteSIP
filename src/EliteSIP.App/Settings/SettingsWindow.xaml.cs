using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EliteSIP.App.Resources;
using EliteSIP.App.Theme;
using EliteSIP.Audio;
using Microsoft.Win32;

namespace EliteSIP.App.Settings;

/// <summary>Настройки менеджера: то, что человек правит себе сам.</summary>
public partial class SettingsWindow : Window
{
    /// <summary>
    /// Проигрыватель прослушивания — тот же, что звонит на входящем. Своего
    /// <c>MediaPlayer</c> у окна больше нет: он не умел ни стандартный звук, ни
    /// OGG и звучал не на том устройстве, что звонок.
    /// </summary>
    private readonly SignalSoundPlayer _sounds;

    private readonly AppearanceService _appearance;

    public SettingsWindow(SettingsViewModel model, AppearanceService appearance, SignalSoundPlayer sounds)
    {
        InitializeComponent();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            ClearValue(TemplateProperty);
            WindowStyle = WindowStyle.SingleBorderWindow;
        }
        _sounds = sounds;
        Model = model;
        _appearance = appearance;
        DataContext = model;

        // Тема применяется сразу и на живых окнах: палитра — это словарь
        // ресурсов, и подменить его можно под открытой панелью. В оригинале
        // соседний с ней переключатель корпуса требовал перезапуска, потому что
        // стекло выбиралось при сборке окон, — здесь выбирать нечего.
        model.Settings.Appearance.PropertyChanged += OnAppearanceChanged;

        // Шкалы звука опрашиваются, только пока окно открыто и виден раздел
        // «Звук»; закрытие окна отпускает и проверку, если она шла.
        Loaded += (_, _) => model.UpdateMeterPolling(windowOpen: true);

        // «Работа» обязана видеть площадку и закрепление, приехавшие из Spark,
        // пока окно открыто.
        model.WatchWorkplace(watch: true);
    }

    public SettingsViewModel Model { get; }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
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

    private void OnCopyMachineClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(Model.MachineID, copy: true);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Буфер занят другим приложением; настройки остаются доступны.
        }
    }

    private void OnTestMicrophoneClick(object sender, RoutedEventArgs e)
    {
        if (Model.CanRunSelfTest)
        {
            Model.RunSelfTest.Execute(null);
        }
    }

    private void OnTestOutputClick(object sender, RoutedEventArgs e)
    {
        if (!Model.CanTestOutput)
        {
            return;
        }
        _sounds.StopPreview();
        _ = _sounds.PreviewRingtone(null, Math.Clamp(Model.Settings.Audio.PlaybackVolume, 0, 1), Model.Settings.Audio.OutputDeviceId);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Полоса заголовка у этого окна системная, и по своей воле она красится
        // по теме Windows, а не по нашей.
        WindowCaption.Apply(this, _appearance.IsDark);
    }

    protected override void OnClosed(EventArgs e)
    {
        Model.Settings.Appearance.PropertyChanged -= OnAppearanceChanged;
        Model.UpdateMeterPolling(windowOpen: false);
        Model.WatchWorkplace(watch: false);

        // Иначе рингтон продолжает звонить после того, как окно закрыли, и
        // остановить его нечем.
        _sounds.StopPreview();

        base.OnClosed(e);
    }

    private void OnAppearanceChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName is nameof(AppearanceSettings.Theme))
        {
            _appearance.Appearance = Model.Settings.Appearance.Theme;
            WindowCaption.Apply(this, _appearance.IsDark);
        }
    }

    private void OnChooseBackgroundClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Strings.Get("BackgroundChoose"),
            Filter = "PNG, JPEG, BMP|*.png;*.jpg;*.jpeg;*.bmp",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) is not true) { return; }
        try
        {
            BackgroundImages.Import(dialog.FileName, BackgroundImages.StoredPath);
            Model.Settings.Appearance.SparkWallpaperHandled = true;
            Model.Settings.Appearance.BackgroundImagePath = BackgroundImages.StoredPath;
            Model.Settings.Appearance.NotifyBackgroundChanged();
            Model.Settings.Appearance.ApplyWallpaperDefaults();
            BackgroundProblem.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or System.Runtime.InteropServices.COMException or ArgumentException or FileFormatException)
        {
            BackgroundProblem.Text = Strings.Get("BackgroundInvalidImage");
            BackgroundProblem.Visibility = Visibility.Visible;
        }
    }

    private void OnResetBackgroundClick(object sender, RoutedEventArgs e)
    {
        Model.Settings.Appearance.ResetBackground();
        BackgroundProblem.Visibility = Visibility.Collapsed;
    }

    private void OnThemeChosen(object sender, RoutedEventArgs e)
        => Model.Settings.Appearance.ThemeChosenByUser = true;

    private void OnTransparencyChosen(object sender, RoutedEventArgs e)
        => Model.Settings.Appearance.TransparencyChosenByUser = true;

    /// <summary>Выбор файла рингтона.</summary>
    private void OnChooseRingtoneClick(object sender, RoutedEventArgs e)
    {
        _sounds.StopPreview();

        var dialog = new OpenFileDialog
        {
            Title = Strings.Get("SectionRingtone"),
            Multiselect = false,

            // Тот же набор, что и в оригинале, минус форматы Apple: CAF и AIFF
            // на Windows не читает ни один системный проигрыватель, и предлагать
            // их значило бы обещать то, чего не будет.
            Filter = "MP3, WAV, OGG|*.mp3;*.wav;*.ogg",
        };

        if (dialog.ShowDialog(this) is not true)
        {
            return;
        }

        Model.Settings.Ringtone.CustomSoundPath = dialog.FileName;
        Model.NotifyRingtoneName();
        ShowRingtoneProblem(null);
    }

    private void OnDefaultRingtoneClick(object sender, RoutedEventArgs e)
    {
        _sounds.StopPreview();
        Model.Settings.Ringtone.CustomSoundPath = null;
        Model.NotifyRingtoneName();
        ShowRingtoneProblem(null);
    }

    /// <summary>Прослушивание — тем же файлом и той же громкостью, что и звонок.</summary>
    private void OnPreviewRingtoneClick(object sender, RoutedEventArgs e)
    {
        _sounds.StopPreview();

        // До 0.1.68 при стандартном рингтоне здесь ничего не играло: окно
        // показывало надпись «Стандартный» вместо звука. Теперь играет тот же
        // проигрыватель, что и на входящем: тот же файл, громкость и устройство.
        var path = Model.Settings.Ringtone.CustomSoundPath;
        if (!string.IsNullOrEmpty(path) && !File.Exists(path))
        {
            // Звонок в этом случае зазвонит стандартным — его и даём услышать,
            // но причину говорим.
            ShowRingtoneProblem(Model.RingtoneName);
        }
        else
        {
            ShowRingtoneProblem(null);
        }

        var ringtone = Model.Settings.Ringtone;
        var readable = _sounds.PreviewRingtone(
            path,
            ringtone.Volume,
            ringtone.Output is RingtoneOutput.CallDevice ? Model.Settings.Audio.OutputDeviceId : null);

        if (!readable)
        {
            ShowRingtoneProblem(Strings.Get("RingtoneUnreadable"));
        }
    }

    private void ShowRingtoneProblem(string? text)
    {
        RingtoneProblem.Text = text ?? string.Empty;
        RingtoneProblem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Спрашивает про перезапуск и только потом меняет язык.
    /// </summary>
    ///
    /// <remarks>
    /// Вопрос задаётся до правки, а не после: согласие здесь дают не на язык, а
    /// на перезапуск со снятием регистрации, и узнавать о нём постфактум
    /// оператор не должен.
    ///
    /// Привязка у списка односторонняя именно поэтому: выбор в свойство
    /// кладёт не она, а этот обработчик — и только после согласия. Отказ
    /// возвращает список к тому, что записано в настройках.
    /// </remarks>
    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || sender is not ComboBox { SelectedValue: LanguageSetting chosen })
        {
            return;
        }

        if (chosen == Model.Settings.Appearance.Language)
        {
            return;
        }

        var answer = Theme.Dialog.Ask(
            this,
            Strings.Get("AppearanceLanguageQuestion"),
            Strings.Get("AppearanceLanguageQuestionBody"),
            confirmTitle: Strings.Get("AppearanceLanguageConfirm"),
            visual: new DialogVisual("settings.languages",
            [
                new("settings.phone-off", Strings.Get("SettingsCallWillEnd")),
                new("settings.rotate-cw", Strings.Get("SettingsRestartEffect")),
                new("settings.server", Strings.Get("SettingsRegistrationEffect")),
            ]));

        if (answer is not DialogAnswer.Confirm)
        {
            // Вернуть список к записанному: отказ не должен оставлять
            // выбранным то, чего не произошло.
            Model.NotifyLanguage();
            return;
        }

        // Порядок важен: перезапуск без записи вернул бы приложение к прежнему
        // языку — и без правки, ради которой его затевали. Запись идёт тем же
        // движением, что и правка (`AutoSave`), то есть до перезапуска.
        Model.Settings.Appearance.Language = chosen;
        RestartRequested?.Invoke();
    }

    /// <summary>Кто открывает «Управление». Ставит приложение.</summary>
    ///
    /// <remarks>
    /// Событием, а не вызовом отсюда: за дверью пароль и другое окно, и решать,
    /// пускать ли, — не дело окна настроек.
    /// </remarks>
    public event Action? AdministrationRequested;

    private void OnAdministrationClick(object sender, RoutedEventArgs e)
        => AdministrationRequested?.Invoke();

    private void OnRenderingSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && sender is ComboBox { SelectedValue: string chosen } && chosen != Model.Settings.Panel.SelectedRendering)
        {
            Model.Settings.Panel.Rendering = chosen;
        }
    }

    private void OnAudioBackendSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || sender is not ComboBox { SelectedValue: string chosen } choice ||
            chosen == Model.Settings.Panel.SelectedAudioBackend)
        {
            return;
        }

        var answer = Theme.Dialog.Ask(
            this,
            Strings.Get("SettingsAudioBackendQuestion"),
            Strings.Get("SettingsAudioBackendQuestionBody"),
            confirmTitle: Strings.Get("AppearanceLanguageConfirm"),
            visual: new DialogVisual("settings.headphones",
            [
                new("settings.phone-off", Strings.Get("SettingsCallWillEnd")),
                new("settings.server", Strings.Get("SettingsRegistrationEffect")),
            ]));

        if (answer != DialogAnswer.Confirm)
        {
            choice.GetBindingExpression(ComboBox.SelectedValueProperty)?.UpdateTarget();
            return;
        }

        Model.Settings.Panel.AudioBackend = chosen;
        RestartRequested?.Invoke();
    }

    public event Action? RestartRequested;
}
