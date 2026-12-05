using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EliteSIP.App.PanelLine;
using EliteSIP.App.Shell;
using EliteSIP.App.Theme;

namespace EliteSIP.App.Tests;

[Collection("Settings popup windows")]
public sealed class StartupAndUpdateTests
{
    [Theory]
    [InlineData(96u, 300, 210)]
    [InlineData(120u, 375, 262)]
    [InlineData(144u, 450, 315)]
    [InlineData(192u, 600, 420)]
    [InlineData(288u, 900, 630)]
    [InlineData(384u, 1200, 840)]
    public void Заставки_обеих_тем_существуют_для_физического_DPI(uint dpi, int width, int height) => WpfHost.Run(() =>
    {
        for (var theme = 0; theme < 2; theme++)
        {
            var path = StartupSplash.ResourceForDpi(null, theme != 0, dpi);
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/EliteSIP.App;component/" + path));
            Assert.NotNull(resource);
            using var stream = resource.Stream;
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var frame = Assert.Single(decoder.Frames);
            Assert.Equal(width, frame.PixelWidth);
            Assert.Equal(height, frame.PixelHeight);
        }
    });

    [Theory]
    [InlineData("{\"Appearance\":{\"Theme\":\"Dark\"}}", false, "Assets/Splash.png")]
    [InlineData("{\"Appearance\":{\"Theme\":\"dark\"}}", false, "Assets/Splash.png")]
    [InlineData("{\"Appearance\":{\"Theme\":\"Light\"}}", true, "Assets/Splash.Light.png")]
    [InlineData("{\"Appearance\":{\"Theme\":\"System\"}}", true, "Assets/Splash.png")]
    [InlineData("{\"Appearance\":{\"Theme\":\"System\"}}", false, "Assets/Splash.Light.png")]
    [InlineData("broken", false, "Assets/Splash.Light.png")]
    [InlineData(null, true, "Assets/Splash.png")]
    public void Ранняя_заставка_учитывает_настройку_или_системную_тему(string? json, bool systemDark, string expected)
        => Assert.Equal(expected, StartupSplash.ResourceFor(json, systemDark));

    [Theory]
    [InlineData(Appearance.Light)]
    [InlineData(Appearance.Dark)]
    public void UpdateCloudUsesProfileAsAnchor(Appearance theme) => WpfHost.Run(() =>
    {
        WpfHost.UseTheme(theme);
        var window = new Panel.PanelWindow(new Panel.PanelViewModel { StatusLabel = "Рабочий профиль" });
        var cloud = Assert.IsType<System.Windows.Controls.Primitives.Popup>(window.FindName("ProfileUpdatePopup"));
        Assert.Same(window.FindName("ProfilePill"), cloud.PlacementTarget);
        Assert.Equal(System.Windows.Controls.Primitives.PlacementMode.Custom, cloud.Placement);

        window.SetUpdateOffer(new Version(1, 0, 14));
        var title = Assert.IsType<TextBlock>(window.FindName("ProfileUpdateVersion"));
        Assert.Contains("1.0.14", title.Text, StringComparison.Ordinal);

        if (Environment.GetEnvironmentVariable("ELITESIP_UPDATE_SCREENSHOT") is { Length: > 0 } directory)
        {
            CaptureUpdateCloud(window, cloud, theme, System.IO.Path.Combine(directory, $"update-cloud-{theme.ToString().ToLowerInvariant()}.png"));
        }

        Assert.False(cloud.IsOpen);
        window.Close();
    });

    private static void CaptureUpdateCloud(Panel.PanelWindow window,
        System.Windows.Controls.Primitives.Popup cloud, Appearance theme, string destination)
    {
        var oldCulture = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        window.SetUpdateOffer(new Version(1, 0, 14));
        var body = WpfHost.Layout(window, 340, 570);
        var anchor = Assert.IsAssignableFrom<FrameworkElement>(cloud.PlacementTarget);
        var bubble = Assert.IsAssignableFrom<FrameworkElement>(cloud.Child);
        var buttons = Descendants(bubble).OfType<Button>().ToArray();
        buttons[^1].Visibility = Visibility.Visible; // состояние при наведении
        bubble.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bubble.Arrange(new Rect(bubble.DesiredSize));
        bubble.UpdateLayout();
        Assert.InRange(bubble.ActualWidth, 140, 180);
        var installLabel = Assert.IsType<TextBlock>(buttons[0].Content);
        Assert.True(installLabel.ActualWidth >= installLabel.DesiredSize.Width);
        Assert.InRange(buttons[0].ActualWidth, 76, 100);

        var placement = Assert.Single(cloud.CustomPopupPlacementCallback!(bubble.RenderSize, anchor.RenderSize, default));
        bubble.UpdateLayout();
        var panelImage = new System.Windows.Media.Imaging.RenderTargetBitmap(340, 570, 96, 96, PixelFormats.Pbgra32);
        panelImage.Render(body);
        var bubbleImage = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(bubble.ActualWidth), (int)Math.Ceiling(bubble.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bubbleImage.Render(bubble);
        Point position = anchor.TranslatePoint(default, body);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(theme is Appearance.Dark ? Color.FromRgb(28, 32, 39) : Color.FromRgb(227, 233, 241)), null, new Rect(0, 0, 388, 370));
            drawing.DrawImage(panelImage, new Rect(24, 66, 340, 570));
            drawing.DrawImage(bubbleImage, new Rect(24 + position.X + placement.Point.X, 66 + position.Y + placement.Point.Y,
                bubbleImage.Width, bubbleImage.Height));
        }
        var image = new System.Windows.Media.Imaging.RenderTargetBitmap(388, 370, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var output = System.IO.File.Create(destination);
        png.Save(output);
        System.Globalization.CultureInfo.CurrentUICulture = oldCulture;
    }

    [Fact]
    public void DismissingUpdateHidesItForOneHour() => WpfHost.Run(() =>
    {
        var schedule = new EliteSIP.App.Settings.MaintenanceSettings();
        using var updates = ReadyUpdate(() => false, schedule);
        Version? visible = null;
        updates.ShowOffer = version => visible = version;
        updates.Offer();
        Assert.NotNull(visible);

        updates.DismissOffer();
        Assert.Null(visible);
        Assert.InRange(schedule.UpdateDeferredUntil!.Value - DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));
        updates.Offer();
        Assert.Null(visible);

        schedule.UpdateDeferredUntil = DateTimeOffset.UtcNow.AddSeconds(-1);
        updates.Offer();
        Assert.NotNull(visible);
    });

    [Fact]
    public void IncomingCallHidesUpdateWithoutSnoozingIt() => WpfHost.Run(() =>
    {
        var schedule = new EliteSIP.App.Settings.MaintenanceSettings();
        bool busy = false;
        using var updates = ReadyUpdate(() => busy, schedule);
        Version? visible = null;
        updates.ShowOffer = version => visible = version;
        updates.Offer();
        Assert.NotNull(visible);

        updates.HideOfferForCall();
        busy = true;
        updates.Offer();
        Assert.Null(visible);
        Assert.Null(schedule.UpdateDeferredUntil);
        busy = false;
        updates.Offer();
        Assert.NotNull(visible);
    });

    [Fact]
    public void AutomaticOfferWaitsAfterCall() => WpfHost.Run(() =>
    {
        using var updates = ReadyUpdate(() => false);
        updates.ShowOffer = version => Assert.Null(version);
        updates.OfferAfterCall();
        updates.Offer();
    });

    private static UpdateService ReadyUpdate(Func<bool> busy, EliteSIP.App.Settings.MaintenanceSettings? schedule = null)
    {
        var service = new UpdateService(busy, _ => { }, () => { }, _ => { }, schedule);
        WpfHost.SetPrivate(service, nameof(UpdateService.ReadyVersion), new Version(1, 2, 3));
        typeof(UpdateService).GetField("_readyInstaller", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic)!.SetValue(service, "staged.exe");
        return service;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child)) { yield return nested; }
        }
    }
}
