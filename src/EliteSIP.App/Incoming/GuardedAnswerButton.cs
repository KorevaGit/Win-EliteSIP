using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EliteSIP.CallGuard;

namespace EliteSIP.App.Incoming;

internal readonly record struct ButtonStamp(uint Time, ScreenPoint Point);
internal readonly record struct ButtonGesture(ButtonStamp Down, ButtonStamp Up);

public sealed class GuardedAnswerButton : Button
{
    private ButtonStamp? _down;
    private ButtonGesture? _releasing;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _down = StampInside(e);
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _down = null;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _releasing = _down is { } down && StampInside(e) is { } up ? new(down, up) : null;
        _down = null;
        try
        {
            // ButtonBase raises Click synchronously during release.
            base.OnMouseLeftButtonUp(e);
        }
        finally
        {
            _releasing = null;
        }
    }

    internal ButtonGesture? TakeGesture()
    {
        var result = _releasing;
        _releasing = null;
        return result;
    }

    private ButtonStamp? StampInside(MouseButtonEventArgs e)
    {
        if (PresentationSource.FromVisual(this) is null || e.StylusDevice is not null)
        {
            return null;
        }

        // Queue coordinates, not the current cursor position (it may have moved).
        var packed = GetMessagePos();
        var point = new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
        return new Rect(RenderSize).Contains(PointFromScreen(point))
            ? new(unchecked((uint)e.Timestamp), new(point.X, point.Y)) : null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetMessagePos();
}

internal sealed class ClickEvidence
{
    private const int Capacity = 16;
    private readonly Queue<(ButtonGesture Gesture, bool Injected)> _completed = new(Capacity);
    private (ButtonStamp Stamp, bool Injected)? _down;

    public void Press(ButtonStamp stamp, bool injected) => _down = (stamp, injected);

    public void Release(ButtonStamp stamp, bool injected)
    {
        if (_down is not { } down) { return; }
        _down = null;
        if (_completed.Count == Capacity) { _completed.Dequeue(); }
        _completed.Enqueue((new ButtonGesture(down.Stamp, stamp), down.Injected || injected));
    }

    public GuardInputSource Consume(ButtonGesture? gesture)
    {
        if (gesture is { } click)
        {
            while (_completed.TryDequeue(out var pair))
            {
                if (pair.Gesture != click) { continue; }
                // Coordinates and native timestamps can collide. An ambiguous
                // match cannot authorize the click, and neither pair can be reused.
                if (_completed.Any(other => other.Gesture == click)) { break; }
                return pair.Injected ? GuardInputSource.Synthetic : GuardInputSource.Mouse;
            }
        }

        _completed.Clear();
        _down = null;
        return GuardInputSource.Unavailable;
    }
}
