using System.Windows;

namespace EliteSIP.App.Shell;

internal static class PanelToggle
{
    public static bool IsShown(Window window) => window.IsVisible && window.WindowState != WindowState.Minimized;

    public static bool Toggle(Window window)
    {
        if (IsShown(window))
        {
            window.Hide();
            return false;
        }

        if (!window.IsVisible) { window.Show(); }
        if (window.WindowState == WindowState.Minimized) { window.WindowState = WindowState.Normal; }
        window.Activate();
        return true;
    }
}
