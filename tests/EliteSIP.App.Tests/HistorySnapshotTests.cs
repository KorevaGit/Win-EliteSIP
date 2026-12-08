using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using EliteSIP.App.History;
using EliteSIP.App.Theme;
using EliteSIP.CallHistory;

namespace EliteSIP.App.Tests;

public sealed class HistorySnapshotTests
{
    [Fact]
    public void Время_звонка_в_истории_включает_секунды()
    {
        var moment = new DateTimeOffset(2026, 12, 8, 15, 57, 42, TimeSpan.Zero);
        var culture = CultureInfo.InvariantCulture;
        var converter = new CallStampConverter();
        var local = moment.ToLocalTime();

        Assert.Equal(local.ToString("HH:mm:ss", culture), converter.Convert(moment, typeof(string), "time", culture));
        Assert.Equal(local.ToString("dd.MM.yyyy", culture), converter.Convert(moment, typeof(string), "date", culture));
        Assert.Equal(local.ToString("HH:mm:ss dd.MM.yyyy", culture), converter.Convert(moment, typeof(string), null, culture));
    }

    [Theory]
    [InlineData(Appearance.Light)]
    [InlineData(Appearance.Dark)]
    public void Сброс_даты_имеет_видимый_значок_даже_при_пустой_истории(Appearance theme) => WpfHost.Run(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"elitesip-day-reset-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new CallHistoryStore(new CallHistoryStore.Settings(path));
            using var appearance = new AppearanceService(System.Windows.Application.Current) { Appearance = theme };
            var model = new CallHistoryViewModel(store, Guid.NewGuid(), "176", true, () => 30);
            model.Calendar.SelectedDay = DateTime.Today;
            var window = new CallHistoryWindow(model, appearance);
            WpfHost.Layout(window, 720, 480);
            var button = (System.Windows.Controls.Button)window.FindName("ClearDayButton");
            var icon = Assert.IsType<Icon>(button.Content);
            Assert.Equal(System.Windows.Visibility.Visible, button.Visibility);
            Assert.NotNull(icon.Shape);
            Assert.InRange(icon.ActualWidth, 17, 19);
            window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Theory]
    [InlineData(Appearance.Light)]
    [InlineData(Appearance.Dark)]
    public void Снимок_содержит_шапку_и_сохраняет_нижние_скругления(Appearance theme) => WpfHost.Run(() =>
    {
        WpfHost.UseTheme(theme);
        var path = Path.Combine(Path.GetTempPath(), $"elitesip-snapshot-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new CallHistoryStore(new CallHistoryStore.Settings(path));
            var model = new CallHistoryViewModel(store, Guid.NewGuid(), "176", true, () => 30);
            using var appearance = new AppearanceService(System.Windows.Application.Current) { Appearance = theme };
            var window = new CallHistoryWindow(model, appearance);
            WpfHost.Layout(window, 700, 500);
            BitmapSource image = window.CreateSnapshot();
            var stride = image.PixelWidth * 4;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            int Difference(int x, int y)
            {
                var offset = y * stride + x * 4;
                return Math.Abs(pixels[offset] - pixels[0]) + Math.Abs(pixels[offset + 1] - pixels[1]) + Math.Abs(pixels[offset + 2] - pixels[2]);
            }
            var textPixels = 0;
            for (var y = 12; y < 110; y++)
            {
                for (var x = 12; x < image.PixelWidth - 12; x++)
                {
                    if (Difference(x, y) > 60)
                    {
                        textPixels++;
                    }
                }
            }
            Assert.True(textPixels > 100, "Шапка снимка пустая или не читается");
            Assert.InRange(Difference(25, image.PixelHeight - 25), 0, 3);
            Assert.InRange(Difference(image.PixelWidth - 25, image.PixelHeight - 25), 0, 3);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + "-wal");
            File.Delete(path + "-shm");
        }
    });
}
