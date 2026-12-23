using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace QuickClip.UI;

/// <summary>The strip under the video: drag the ends to trim, drag anywhere else to move through the clip.</summary>
public sealed class Timeline : FrameworkElement
{
    private enum Part { None, Start, End, Playhead }

    private const double Pad = 10;
    private static readonly Brush Track = Frozen(Color.FromRgb(58, 58, 64));
    private static readonly Brush Kept = Frozen(Color.FromRgb(120, 44, 48));
    private static readonly Brush Handle = Frozen(Color.FromRgb(235, 64, 64));
    private static readonly Brush Head = Frozen(Colors.White);
    private Part _dragging;

    public double Length { get; private set; }
    public double Start { get; private set; }
    public double End { get; private set; }
    public double Position { get; private set; }

    public event Action<double>? Scrubbed;
    public event Action? TrimChanged;

    public Timeline() { Height = 44; Focusable = false; Cursor = Cursors.Hand; }

    public void Reset(double length)
    {
        (Length, Start, End, Position) = (length, 0, length, 0);
        InvalidateVisual();
        TrimChanged?.Invoke();
    }

    public void SetPosition(double seconds) { Position = Math.Clamp(seconds, 0, Length); InvalidateVisual(); }
    public void SetStart(double seconds) { Start = Math.Clamp(seconds, 0, Math.Max(0, End - 0.2)); InvalidateVisual(); TrimChanged?.Invoke(); }
    public void SetEnd(double seconds) { End = Math.Clamp(seconds, Math.Min(Length, Start + 0.2), Length); InvalidateVisual(); TrimChanged?.Invoke(); }

    private double ToX(double seconds) => Pad + (Length <= 0 ? 0 : seconds / Length) * Math.Max(1, ActualWidth - Pad * 2);
    private double ToSeconds(double x) => Math.Clamp((x - Pad) / Math.Max(1, ActualWidth - Pad * 2), 0, 1) * Length;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so clicks land anywhere
        dc.DrawRectangle(Track, null, new Rect(Pad, 10, Math.Max(0, ActualWidth - Pad * 2), 24));
        if (Length <= 0) return;
        double a = ToX(Start), b = ToX(End), p = ToX(Position);
        dc.DrawRectangle(Kept, null, new Rect(a, 10, Math.Max(0, b - a), 24));
        dc.DrawRoundedRectangle(Handle, null, new Rect(a - 8, 6, 8, 32), 2, 2);
        dc.DrawRoundedRectangle(Handle, null, new Rect(b, 6, 8, 32), 2, 2);
        dc.DrawRectangle(Head, null, new Rect(p - 1, 4, 2, 36));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Length <= 0) return;
        var x = e.GetPosition(this).X;
        double a = ToX(Start) - 4, b = ToX(End) + 4;
        _dragging = Math.Abs(x - a) <= 9 && Math.Abs(x - a) <= Math.Abs(x - b) ? Part.Start : Math.Abs(x - b) <= 9 ? Part.End : Part.Playhead;
        CaptureMouse();
        Drag(x);
    }

    protected override void OnMouseMove(MouseEventArgs e) { if (_dragging != Part.None) Drag(e.GetPosition(this).X); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) => _dragging = Part.None;

    private void Drag(double x)
    {
        var t = ToSeconds(x);
        if (_dragging == Part.Start) { SetStart(t); t = Start; }
        if (_dragging == Part.End) { SetEnd(t); t = End; }
        SetPosition(t);
        Scrubbed?.Invoke(t);
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
