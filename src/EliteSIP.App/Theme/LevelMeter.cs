using System.Windows;
using System.Windows.Media;

namespace EliteSIP.App.Theme;

/// <summary>
/// Сегментная шкала уровня: «Голос» и «Звук» в проверке звука.
/// </summary>
///
/// <remarks>
/// <para>
/// <b>Корень, а не линейно и не в децибелах.</b> Слух логарифмический, и
/// линейная шкала на обычной речи едва отрывается от нуля — выглядит как
/// «микрофон почти не слышит». Децибелы честнее, но тянут тишину на треть
/// шкалы. Корень от линейного уровня — середина, которой пользуется и
/// macOS-версия: речь ложится на середину, крик — в жёлтое.
/// </para>
/// <para>
/// <b>Цвета по месту, а не по уровню.</b> Сегменты до 75 % шкалы зелёные, до
/// 92 % жёлтые, выше красные — там начинается мягкое ограничение, и собеседник
/// слышит сжатый голос. Пик держится полсекунды: глаз не успевает за слогами,
/// а пиковая чёрточка показывает, до куда дошло.
/// </para>
/// </remarks>
public sealed class LevelMeter : FrameworkElement
{
    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(
        nameof(ActiveBrush), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? ActiveBrush { get => (Brush?)GetValue(ActiveBrushProperty); set => SetValue(ActiveBrushProperty, value); }
    public Brush? TrackBrush { get => (Brush?)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    /// <summary>Уровень, линейный: 0 — тишина, 1 — полная шкала.</summary>
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level),
        typeof(double),
        typeof(LevelMeter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnLevelChanged));

    private const int Segments = 24;
    private const double GreenUntil = 0.75;
    private const double YellowUntil = 0.92;
    private const double Gap = 2;

    private static readonly TimeSpan PeakHold = TimeSpan.FromMilliseconds(500);

    private static readonly Brush Green = Frozen(Color.FromRgb(0x34, 0xC7, 0x59));
    private static readonly Brush Yellow = Frozen(Color.FromRgb(0xFF, 0xCC, 0x00));
    private static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x3B, 0x30));

    private double _shown;
    private double _peak;
    private DateTime _peakAt;

    public LevelMeter()
    {
        Height = 10;
        SnapsToDevicePixels = true;
    }

    public double Level
    {
        get => (double)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    private static void OnLevelChanged(DependencyObject owner, DependencyPropertyChangedEventArgs change)
    {
        var meter = (LevelMeter)owner;
        meter._shown = Math.Sqrt(Math.Clamp((double)change.NewValue, 0, 1));

        if (meter._shown == 0)
        {
            meter._peak = 0;
            return;
        }

        var now = DateTime.UtcNow;
        if (meter._shown >= meter._peak || now - meter._peakAt > PeakHold)
        {
            meter._peak = meter._shown;
            meter._peakAt = now;
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var unlit = TrackBrush ?? TryFindResource("SeparatorBrush") as Brush ?? Brushes.LightGray;
        var segments = Math.Clamp((int)(width / (2 * Gap)), 1, Segments);
        var segment = (width - (Gap * (segments - 1))) / segments;
        var lit = (int)Math.Round(_shown * segments);
        var peak = Math.Clamp((int)Math.Ceiling(_peak * segments) - 1, -1, segments - 1);

        for (var index = 0; index < segments; index++)
        {
            var position = (index + 1) / (double)segments;
            var color = position <= GreenUntil ? Green : position <= YellowUntil ? Yellow : Red;
            var on = index < lit || (index == peak && _peak > 0.02);

            drawingContext.DrawRoundedRectangle(
                on ? ActiveBrush ?? color : unlit,
                null,
                new Rect(index * (segment + Gap), 0, segment, height),
                1.5,
                1.5);
        }
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
