// The Liquid Glass material: live blur window, the drawn glass surface, and the motion engine.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Comp = Windows.UI.Composition;

// Real background blur, clipped to a smooth rounded shape.
// The classic accent-blur hack ignores window regions on Windows 11, so this uses the Windows.UI.Composition
// host backdrop brush with a rounded geometric clip. It lives in its own window under the layered window it
// serves, because DWM draws composition content above a layered window's own pixels.
class Glass : IDisposable
{
    static object queue;
    static Comp.Compositor comp;
    static bool failed;
    public static bool Disabled; // offscreen rendering

    public IntPtr Hwnd;
    HwndSource src;
    object target;
    Comp.SpriteVisual vis;
    Comp.CompositionRoundedRectangleGeometry geo;
    Int32Rect hitRect = new Int32Rect(-1, -1, 0, 0);

    public static bool Supported
    {
        get
        {
            if (failed || Disabled) return false;
            int b;
            object build = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0");
            return int.TryParse(build as string, out b) && b >= 22000; // shortcut: Windows 10 gets a frosted tint, no live blur
        }
    }

    public static Glass Create(bool topmost)
    {
        if (!Supported) return null;
        try
        {
            if (comp == null)
            {
                N.CreateDispatcherQueueController(new N.DQO { Size = 12, Thread = 2, Apartment = 2 }, out queue);
                comp = new Comp.Compositor();
            }
            var g = new Glass();
            g.src = new HwndSource(new HwndSourceParameters("Liquid Dock Glass")
            {
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = 0x00200000 | (topmost ? 0x8 : 0) | N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE, // no redirection bitmap
                Width = 1, Height = 1
            });
            g.Hwnd = g.src.Handle;
            int on = 1;
            N.DwmSetWindowAttribute(g.Hwnd, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, ref on, 4);
            ((ICompositorDesktopInterop)(object)comp).CreateDesktopWindowTarget(g.Hwnd, true, out g.target);
            g.vis = comp.CreateSpriteVisual();
            g.vis.Brush = comp.CreateHostBackdropBrush();
            g.geo = comp.CreateRoundedRectangleGeometry();
            g.vis.Clip = comp.CreateGeometricClip(g.geo);
            ((Comp.Desktop.DesktopWindowTarget)g.target).Root = g.vis;
            return g;
        }
        catch (Exception e)
        {
            Store.Log("live blur unavailable: " + e.Message);
            failed = true;
            return null;
        }
    }

    public void Place(N.RECT r, bool visible)
    {
        N.SetWindowPos(Hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
            N.SWP_NOACTIVATE | N.SWP_NOZORDER | (visible ? N.SWP_SHOWWINDOW : N.SWP_HIDEWINDOW));
    }

    public void SetTopmost(bool on)
    {
        N.SetWindowPos(Hwnd, on ? N.HWND_TOPMOST : N.HWND_NOTOPMOST, 0, 0, 0, 0, N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE);
    }

    // r is in DIPs relative to the window; dpi converts to device pixels.
    public void Update(Rect r, double radius, double dpi, double opacity, bool visible)
    {
        visible = visible && opacity > 0.003 && r.Width > 0 && r.Height > 0;
        vis.IsVisible = visible;
        // The window region tracks the glass so the rest of this window lets clicks through
        // (the layered window above covers the glass itself). Windows rejects WS_EX_LAYERED here.
        var hit = visible ? new Int32Rect((int)Math.Floor(r.X * dpi), (int)Math.Floor(r.Y * dpi), (int)Math.Ceiling(r.Width * dpi) + 1, (int)Math.Ceiling(r.Height * dpi) + 1) : Int32Rect.Empty;
        if (hit != hitRect)
        {
            hitRect = hit;
            N.SetWindowRgn(Hwnd, N.CreateRectRgn(hit.X, hit.Y, hit.X + hit.Width, hit.Y + hit.Height), false); // the window owns the region
        }
        if (!visible) return;
        var size = new Vector2((float)(r.Width * dpi), (float)(r.Height * dpi));
        vis.Offset = new Vector3((float)(r.X * dpi), (float)(r.Y * dpi), 0);
        vis.Size = size; geo.Size = size;
        float rad = (float)(Math.Min(radius, Math.Min(r.Width, r.Height) / 2) * dpi);
        geo.CornerRadius = new Vector2(rad, rad);
        vis.Opacity = (float)Math.Min(1, opacity);
    }

    public void Dispose()
    {
        try { vis.Dispose(); ((IDisposable)target).Dispose(); } catch { }
        src.Dispose();
    }
}

// Draws the glass surface (tint, reflections, rim light, shadow) on top of the blur.
static class GlassLook
{
    class Look { public Brush Fill, Sheen; public Pen Glow, Rim, InnerRim; public Pen[] Shadow; }
    static readonly Dictionary<string, Look> cache = new Dictionary<string, Look>();

    public static Color TintColor(Settings s, bool light)
    {
        var c = s.Tint == "" ? (Color?)null : Settings.ParseColor(s.Tint);
        return c ?? (light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x1C, 0x1C, 0x1E));
    }

    static Color W(double a) { return Color.FromArgb((byte)Math.Max(0, Math.Min(255, a * 255)), 255, 255, 255); }

    static LinearGradientBrush Grad(Point a, Point b, params Color[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = a, EndPoint = b };
        for (int i = 0; i < stops.Length; i++) g.GradientStops.Add(new GradientStop(stops[i], (double)i / (stops.Length - 1)));
        g.Freeze();
        return g;
    }

    static Pen P(Brush b, double t) { var p = new Pen(b, t); p.Freeze(); return p; }

    static Look Get(Settings s, bool light, bool blur, double minTint, double? opacity)
    {
        string key = string.Join("|", s.Tint, s.TintOpacity, s.Reflection, s.Border, s.Shadow, light, blur, minTint, opacity);
        Look l;
        if (cache.TryGetValue(key, out l)) return l;
        if (cache.Count > 32) cache.Clear();
        double refl = s.Reflection / 100, border = s.Border / 100, shadow = s.Shadow / 100;
        double a = opacity.HasValue ? Math.Max(0, Math.Min(1, opacity.Value)) : Math.Max(minTint, Math.Min(0.97, s.TintOpacity / 100 + (blur ? 0 : 0.6)));
        var tint = TintColor(s, light);
        var top = Color.FromArgb((byte)(Math.Min(1, a + 0.05 * refl) * 255), (byte)(tint.R + (255 - tint.R) * 0.1 * refl), (byte)(tint.G + (255 - tint.G) * 0.1 * refl), (byte)(tint.B + (255 - tint.B) * 0.1 * refl));
        var bottom = Color.FromArgb((byte)(a * 255), tint.R, tint.G, tint.B);
        double rimK = light ? 1 : 0.62;
        l = new Look
        {
            Fill = Grad(new Point(0, 0), new Point(0, 1), top, bottom),
            Sheen = Grad(new Point(0, 0), new Point(0, 1), W((light ? 0.24 : 0.13) * refl), W(0.05 * refl), W(0), W(0)),
            Glow = P(Grad(new Point(0, 0), new Point(1, 1), W(0.17 * refl), W(0.03 * refl), W(0.11 * refl)), 6),
            Rim = P(Grad(new Point(0, 0), new Point(1, 1), W(0.95 * border * rimK), W(0.32 * border * rimK), W(0.7 * border * rimK)), 1),
            InnerRim = P(Grad(new Point(0, 0), new Point(0, 1), W(0.3 * border), W(0), W(0.12 * border)), 1),
            Shadow = new Pen[4]
        };
        double[] sa = { 0.30, 0.17, 0.09, 0.04 };
        for (int i = 0; i < 4; i++)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(sa[i] * shadow * (light ? 0.6 : 1) * 255), 0, 0, 0));
            b.Freeze();
            l.Shadow[i] = P(b, 2.2);
        }
        cache[key] = l;
        return l;
    }

    public static void Draw(DrawingContext dc, Rect r, double radius, Settings s, bool light, bool blur, double minTint = 0, double? opacity = null)
    {
        if (r.Width <= 2 || r.Height <= 2) return;
        var l = Get(s, light, blur, minTint, opacity);
        radius = Math.Max(0, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
        for (int i = 0; i < l.Shadow.Length; i++)
        {
            double e = 1 + i * 2.2;
            if (l.Shadow[i].Brush is SolidColorBrush && ((SolidColorBrush)l.Shadow[i].Brush).Color.A > 0)
                dc.DrawRoundedRectangle(null, l.Shadow[i], Inflate(r, e), radius + e, radius + e);
        }
        dc.DrawRoundedRectangle(l.Fill, null, r, radius, radius);
        dc.PushClip(new RectangleGeometry(r, radius, radius));
        dc.DrawRectangle(l.Sheen, null, r);
        dc.DrawRoundedRectangle(null, l.Glow, Inflate(r, -3), Math.Max(0, radius - 3), Math.Max(0, radius - 3));
        dc.Pop();
        dc.DrawRoundedRectangle(null, l.Rim, Inflate(r, -0.5), Math.Max(0, radius - 0.5), Math.Max(0, radius - 0.5));
        dc.DrawRoundedRectangle(null, l.InnerRim, Inflate(r, -1.5), Math.Max(0, radius - 1.5), Math.Max(0, radius - 1.5));
    }

    public static Rect Inflate(Rect r, double d) { r.Inflate(d, d); return r; }
}

// A FrameworkElement that paints the glass material behind its children (used by panels and settings).
class GlassBackdrop : FrameworkElement
{
    public double Radius = 18, MinTint;
    public Func<Settings> Look = () => App.S;
    public bool BlurBehind;
    public double? OpacityOverride;
    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(0, 0, ActualWidth, ActualHeight);
        GlassLook.Draw(dc, r, Radius, Look(), Theme.Light, BlurBehind, MinTint, OpacityOverride);
    }
}

public struct Anim
{
    public double X, V, T;
    public Anim(double v) { X = v; T = v; V = 0; }
    public void Snap() { X = T; V = 0; }
}

static class Motion
{
    // Advances one animated value; returns true while it is still moving.
    public static bool Run(ref Anim a, double dt, Settings s)
    {
        if (!s.Animations || dt <= 0)
        {
            bool moved = a.X != a.T;
            a.Snap();
            return moved && s.Animations;
        }
        double speed = s.Speed / 100;
        if (s.Motion == MotionKind.Spring)
        {
            double k = 240 * speed * speed, zeta = 1 - 0.72 * s.Springiness / 100, c = 2 * zeta * Math.Sqrt(k);
            int n = Math.Max(1, (int)Math.Ceiling(dt / 0.004));
            double h = dt / n;
            for (int i = 0; i < n; i++) { a.V += (k * (a.T - a.X) - c * a.V) * h; a.X += a.V * h; }
            if (Math.Abs(a.T - a.X) < 0.002 && Math.Abs(a.V) < 0.02) { a.Snap(); return false; }
            return true;
        }
        if (Math.Abs(a.T - a.X) < 0.002) { a.Snap(); return false; }
        a.X += (a.T - a.X) * (1 - Math.Exp(-dt * 14 * speed));
        a.V = 0;
        return true;
    }

    public static bool Ease(ref double x, double target, double dt, Settings s, double rate)
    {
        if (!s.Animations || Math.Abs(target - x) < 0.002) { bool moved = x != target; x = target; return moved && s.Animations; }
        x += (target - x) * (1 - Math.Exp(-dt * rate * s.Speed / 100));
        return true;
    }
}

// Runs a step function once per display frame while it reports motion, then goes fully idle.
class Animator
{
    readonly Func<double, bool> step;
    readonly Action render;
    readonly Stopwatch clock = Stopwatch.StartNew();
    bool running;
    double last;

    public Animator(Func<double, bool> step, Action render) { this.step = step; this.render = render; }

    public void Kick()
    {
        if (running) return;
        running = true;
        last = clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += Frame;
    }

    void Frame(object s, EventArgs e)
    {
        double t = clock.Elapsed.TotalSeconds, dt = Math.Max(0, Math.Min(t - last, 0.05));
        last = t;
        bool busy = step(dt);
        render();
        if (!busy) Stop();
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        CompositionTarget.Rendering -= Frame;
    }
}
