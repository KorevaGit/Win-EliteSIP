using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using EliteSIP.App.Resources;
using EliteSIP.App.Settings;
using EliteSIP.App.Theme;

namespace EliteSIP.App.Admin;

/// <summary>Окно «Управление»: настройки рабочего места за паролем.</summary>
public partial class AdministrationWindow : Window
{
    private readonly AppearanceService _appearance;

    public AdministrationWindow(AdministrationViewModel model, AppearanceService appearance)
    {
        InitializeComponent();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            ClearValue(TemplateProperty);
        }
        else
        {
            WindowStyle = WindowStyle.None;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 32, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false,
            });
        }
        Model = model;
        _appearance = appearance;
        DataContext = model;
        model.WatchAccountSelection(true);
    }

    public AdministrationViewModel Model { get; }

    protected override void OnClosed(EventArgs e)
    {
        Model.WatchAccountSelection(false);
        base.OnClosed(e);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) { SystemCommands.RestoreWindow(this); }
        else { SystemCommands.MaximizeWindow(this); }
    }
    private void OnCaptionCloseClick(object sender, RoutedEventArgs e) => Close();
    private void OnAccountAddClick(object sender, RoutedEventArgs e) => Model.AddAccount();
    private void OnAccountRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AdminAccountDraft account }) { Model.RemoveAccount(account); }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowCaption.Apply(this, _appearance.IsDark);
    }

    /// <summary>Закрытие с несохранённым спрашивает, а не выбирает за человека.</summary>
    ///
    /// <remarks>
    /// Молча применить — значит применить то, чего не подтверждали; молча
    /// выбросить — значит потерять работу, которую делали. Спрашивается ровно
    /// один раз и только когда есть о чём.
    /// </remarks>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        if (!Model.IsDirty)
        {
            return;
        }

        var answer = Theme.Dialog.Ask(
            this,
            Strings.Get("AdminCloseDirtyTitle"),
            Strings.Get("AdminCloseDirtyBody"),
            DialogButtons.SaveDiscardCancel);

        switch (answer)
        {
            case DialogAnswer.Confirm:
                if (Model.CanSave) { Model.Save(); }
                else { e.Cancel = true; }
                break;

            case DialogAnswer.Discard:
                Model.Revert();
                break;

            default:
                e.Cancel = true;
                break;
        }
    }

    /// <summary>Сохранение: подтвердить, записать, закрыть.</summary>
    ///
    /// <remarks>
    /// Подтверждение дублирует предупреждение со входа — намеренно, как в
    /// оригинале: между входом и нажатием проходит вся настройка рабочего
    /// места, и прочитанное на входе к этому моменту забыто.
    ///
    /// Окно закрывается следом. Молча оставаться открытым после записи оно не
    /// должно: единственным откликом на нажатие была гаснущая точка, и
    /// «Сохранить» выглядела кнопкой, которая ничего не делает.
    /// </remarks>
    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!Model.CanSave) { return; }
        var answer = Theme.Dialog.Ask(
            this,
            Strings.Get("AdminSaveConfirmTitle"),
            Strings.Get("AdminSaveConfirmBody"),
            confirmTitle: Strings.Get("AdminSave"));

        if (answer is not DialogAnswer.Confirm)
        {
            return;
        }

        Model.Save();
        Close();
    }

    private void OnRevertClick(object sender, RoutedEventArgs e) => Model.Revert();

    private void OnMacroAddClick(object sender, RoutedEventArgs e) => Model.AddMacro();

    private void OnMacroRemoveClick(object sender, RoutedEventArgs e)
    {
        if (Macro(sender) is { } macro)
        {
            Model.RemoveMacro(macro);
        }
    }

    private void OnMacroUpClick(object sender, RoutedEventArgs e)
    {
        if (Macro(sender) is { } macro)
        {
            Model.MoveMacro(macro, offset: -1);
        }
    }

    private void OnMacroDownClick(object sender, RoutedEventArgs e)
    {
        if (Macro(sender) is { } macro)
        {
            Model.MoveMacro(macro, offset: 1);
        }
    }

    private static MacroSetting? Macro(object sender)
        => (sender as FrameworkElement)?.DataContext as MacroSetting;

    private void OnKnockAddClick(object sender, RoutedEventArgs e) => Model.AddKnockStep();

    private void OnKnockRemoveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PortKnockStepSetting step)
        {
            Model.RemoveKnockStep(step);
        }
    }

    private void OnFilterAddClick(object sender, RoutedEventArgs e) => Model.AddFilterRule();

    private void OnFilterBaseClick(object sender, RoutedEventArgs e) => Model.AddBaseFilter();

    private void OnTransferAddClick(object sender, RoutedEventArgs e) => Model.AddTransferRule();

    private void OnRuleRemoveClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CallRuleSetting rule)
        {
            Model.RemoveRule(rule);
        }
    }

    private void OnNewPasswordChanged(object sender, RoutedEventArgs e)
        => Model.NewPassword = NewPasswordField.Password;

    private void OnRepeatedPasswordChanged(object sender, RoutedEventArgs e)
        => Model.RepeatedPassword = RepeatedPasswordField.Password;

    private void OnSetPasswordClick(object sender, RoutedEventArgs e)
    {
        Model.SetPassword();

        // Поля очищаются и здесь: модель их обнулила, но `PasswordBox` не
        // привязывается — пароль в привязке был бы паролем в памяти дерева
        // элементов, а не только в поле.
        NewPasswordField.Clear();
        RepeatedPasswordField.Clear();
    }

    private void OnRemovePasswordClick(object sender, RoutedEventArgs e)
    {
        var answer = Theme.Dialog.Ask(
            this,
            Strings.Get("AdminRemovePasswordTitle"),
            Strings.Get("AdminRemovePasswordBody"),
            confirmTitle: Strings.Get("AdminRemovePasswordConfirm"));

        if (answer is DialogAnswer.Confirm)
        {
            Model.RemovePassword();
        }
    }

    /// <summary>Стирает машину по решению администратора.</summary>
    ///
    /// <remarks>
    /// Дорога та же, что и у отзыва панели: файлы стираются и приложение
    /// перезапускается, встречая человека мастером. Двух разных сбросов быть не
    /// должно — машина обязана прийти в одно состояние, кто бы её ни стёр.
    ///
    /// Подтверждение с отсчётом, а не обычное: цена нажатия — стёртое рабочее
    /// место, и вернуть его нечем. Проверка «не в разговоре» повторяется здесь,
    /// хотя кнопка и погашена: между открытием раздела и нажатием проходит
    /// чтение двух абзацев и десять секунд отсчёта, и вызов за это время
    /// успевает начаться.
    /// </remarks>
    private void OnResetMachineClick(object sender, RoutedEventArgs e)
    {
        if (!Model.CanResetMachine)
        {
            return;
        }

        var answer = Theme.Dialog.Ask(
            this,
            Strings.Get("AdminResetConfirmTitle"),
            Strings.Get("AdminResetConfirmBody"),
            confirmTitle: Strings.Get("AdminResetConfirmButton"),
            footnote: Strings.Get("AdminResetConfirmFootnote"),
            countdownSeconds: 10,
            destructive: true);

        if (answer is not DialogAnswer.Confirm || !Model.CanResetMachine)
        {
            return;
        }

        var reset = Model.ResetMachine;

        // Черновик снимается до закрытия: иначе окно спросило бы про
        // несохранённое, которое через мгновение будет стёрто вместе со всем
        // остальным. Вопрос, у которого оба ответа означают одно, задавать
        // незачем.
        Model.Revert();
        Close();

        // Через очередь, а не отсюда: сброс закрывает окна и завершает
        // приложение, а мы всё ещё внутри обработчика нажатия в окне, которое
        // только что закрыли.
        Dispatcher.BeginInvoke(reset);
    }

    /// <summary>Показывает папку с настройками и журналом.</summary>
    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var folder = Path.GetDirectoryName(AdministrationViewModel.SettingsPath);
        if (folder is null || !Directory.Exists(folder))
        {
            return;
        }

        // Проводник, а не открытие файла: настроек в папке несколько, и
        // поддержке нужны они все вместе с журналом.
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    }
}
