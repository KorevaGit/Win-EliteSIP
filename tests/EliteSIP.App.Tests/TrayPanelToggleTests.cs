using System.Windows;
using EliteSIP.App.Panel;
using EliteSIP.App.Shell;

namespace EliteSIP.App.Tests;

[Collection("Settings popup windows")]
public sealed class TrayPanelToggleTests
{
    [Fact]
    public void Щелчок_по_значку_разворачивает_свёрнутую_панель() => WpfHost.Run(() =>
    {
        var window = Panel();
        try
        {
            window.Show();
            window.WindowState = WindowState.Minimized;
            Idle(window);

            Assert.False(PanelToggle.IsShown(window));
            Assert.True(PanelToggle.Toggle(window));
            Idle(window);

            Assert.True(window.IsVisible);
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.True(PanelToggle.IsShown(window));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Щелчок_прячет_открытую_и_показывает_спрятанную() => WpfHost.Run(() =>
    {
        var window = Panel();
        try
        {
            window.Show();
            Idle(window);

            Assert.False(PanelToggle.Toggle(window));
            Assert.False(window.IsVisible);

            Assert.True(PanelToggle.Toggle(window));
            Assert.True(window.IsVisible);
            Assert.Equal(WindowState.Normal, window.WindowState);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Спрятанная_свёрнутой_панель_показывается_развёрнутой() => WpfHost.Run(() =>
    {
        var window = Panel();
        try
        {
            window.Show();
            window.WindowState = WindowState.Minimized;
            window.Hide();
            Idle(window);

            Assert.True(PanelToggle.Toggle(window));
            Idle(window);

            Assert.True(window.IsVisible);
            Assert.Equal(WindowState.Normal, window.WindowState);
        }
        finally { window.Close(); }
    });

    private static PanelWindow Panel() => new(new PanelViewModel())
    {
        ShowActivated = false,
        ShowInTaskbar = false,
        Opacity = 0,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = 30,
        Top = 30,
        AllowsClosing = true,
    };

    private static void Idle(Window window) =>
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
}
