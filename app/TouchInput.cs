using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace Y70Panel;

/// <summary>
/// Wertet Berührungen selbst aus (Tippen, Wischen, Regler) und gibt sie nicht an Windows weiter.
/// Sonst erzeugt Windows daraus Mausklicks und zieht den Mauszeiger auf das Y70-Display.
/// Die echte Maus läuft unverändert über WPF.
/// </summary>
public sealed class TouchInput
{
    const int PointerUpdate = 0x0245, PointerDown = 0x0246, PointerUp = 0x0247, PointerEnter = 0x0249, PointerLeave = 0x024A, PointerCaptureChanged = 0x024C;
    const int TouchType = 2;
    const double Slop = 24;            // ab dieser Strecke ist es ein Wischen, kein Tippen

    readonly FrameworkElement _root;
    uint? _id;                         // nur der erste Finger zählt
    Point _start, _last;
    int _lastTime;
    double _velocity;                  // Einheiten pro Millisekunde
    Button? _button;
    ITouchDrag? _target;               // Regler oder Diagramm unter dem Finger
    bool _dragging;
    ScrollViewer? _scroll;
    bool _panning, _coasting;
    TimeSpan _frame;

    /// <summary>Wird bei jeder Berührung gefragt; true heißt, sie hat nur das gedimmte Display geweckt.</summary>
    public Func<bool>? Wake { get; set; }

    public TouchInput(IntPtr hwnd, FrameworkElement root)
    {
        _root = root;
        HwndSource.FromHwnd(hwnd)!.AddHook(Hook);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is not (PointerUpdate or PointerDown or PointerUp or PointerEnter or PointerLeave or PointerCaptureChanged)) return IntPtr.Zero;
        uint id = (uint)(wParam.ToInt64() & 0xFFFF);
        if (_id != id && !(GetPointerType(id, out var type) && type == TouchType)) return IntPtr.Zero;

        handled = true;
        if (msg == PointerCaptureChanged) { if (_id == id) Reset(); return IntPtr.Zero; }
        long l = lParam.ToInt64();
        var p = _root.PointFromScreen(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
        if (msg == PointerDown && _id == null) Down(id, p);
        else if (_id == id && msg == PointerUpdate) Move(p);
        else if (_id == id && msg == PointerUp) Up(p);
        return IntPtr.Zero;
    }

    void Down(uint id, Point p)
    {
        bool wasCoasting = _coasting;
        Coast(false);
        if (Wake?.Invoke() == true) return;
        _id = id; _start = _last = p; _lastTime = Environment.TickCount; _velocity = 0; _panning = false;
        for (var e = _root.InputHitTest(p) as DependencyObject; e != null; e = Parent(e))
        {
            if (e is ITouchDrag { Interactive: true } d) _target ??= d;
            else if (e is Button { IsEnabled: true } b) _button ??= b;
            else if (e is ScrollViewer s) { _scroll ??= s; }
        }
        if (wasCoasting) _button = null;                 // Antippen stoppt nur das Ausrollen
        if (_target != null) { _button = null; if (_scroll == null) { _dragging = true; Drag(p); } }
        if (_button != null) _button.Opacity = 0.6;
    }

    void Drag(Point p) => _target!.DragTo(_root.TranslatePoint(p, (UIElement)_target));

    void Move(Point p)
    {
        if (_dragging) { Drag(p); return; }
        if (!_panning)
        {
            if ((p - _start).Length < Slop) return;
            ReleaseButton();
            // Waagerecht bewegt den Regler, senkrecht rollt die Seite: so verstellt Blättern keine Lautstärke
            if (_target != null && Math.Abs(p.X - _start.X) > Math.Abs(p.Y - _start.Y)) { _dragging = true; Drag(p); return; }
            _panning = true;
            _last = p; _lastTime = Environment.TickCount;
            return;
        }
        int now = Environment.TickCount, dt = now - _lastTime;
        double dy = _last.Y - p.Y;
        _scroll?.ScrollToVerticalOffset(_scroll.VerticalOffset + dy);
        _last = p;
        if (dt > 0) { _velocity = _velocity * 0.6 + dy / dt * 0.4; _lastTime = now; }
    }

    void Up(Point p)
    {
        if (_target != null && !_panning) Drag(p);       // auch einfaches Antippen setzt den Wert
        var tapped = _panning ? null : _button;
        bool coast = _panning && _scroll != null && Math.Abs(_velocity) > 0.15 && Environment.TickCount - _lastTime < 80;
        var scroll = _scroll;
        Reset();
        if (coast) { _scroll = scroll; Coast(true); }
        // Erst nach der Zeigernachricht auslösen: ein Klick kann Dialoge öffnen
        if (tapped != null) _root.Dispatcher.BeginInvoke(() => tapped.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, tapped)));
    }

    void Reset()
    {
        ReleaseButton();
        _id = null; _target = null; _dragging = false; _scroll = null; _panning = false;
    }

    void ReleaseButton()
    {
        _button?.ClearValue(UIElement.OpacityProperty);
        _button = null;
    }

    // Ausrollen nach dem Wischen; der Bildtakt läuft nur, solange sich etwas bewegt
    void Coast(bool on)
    {
        if (on == _coasting) return;
        _coasting = on;
        _frame = TimeSpan.Zero;
        if (on) CompositionTarget.Rendering += Frame; else { CompositionTarget.Rendering -= Frame; _scroll = null; }
    }

    void Frame(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (_frame == TimeSpan.Zero) { _frame = t; return; }
        double dt = Math.Min(50, (t - _frame).TotalMilliseconds);
        if (dt <= 0) return;
        _frame = t;
        _velocity *= Math.Exp(-dt / 325);
        if (_scroll == null || Math.Abs(_velocity) < 0.03) { Coast(false); return; }
        double before = _scroll.VerticalOffset, target = Math.Clamp(before + _velocity * dt, 0, _scroll.ScrollableHeight);
        if (target == before) { Coast(false); return; }
        _scroll.ScrollToVerticalOffset(target);
    }

    static DependencyObject? Parent(DependencyObject e) =>
        (e is Visual ? VisualTreeHelper.GetParent(e) : null) ?? LogicalTreeHelper.GetParent(e);

    [DllImport("user32.dll")] static extern bool GetPointerType(uint id, out int type);
}
