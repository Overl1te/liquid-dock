// The dock window: placement on the chosen display, hiding rules, input, menus and panels.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

class Surface : FrameworkElement
{
    readonly Action<DrawingContext> draw;
    public Surface(Action<DrawingContext> draw) { this.draw = draw; }
    protected override void OnRender(DrawingContext dc) { draw(dc); }
}

class Dock : Window
{
    public readonly DockCore Core;
    public event Action<List<AppGroup>> RunningChanged = delegate { };
    public string HotkeyStatus = "";
    public bool UserHidden { get { return userHidden; } }

    readonly Animator anim;
    readonly Ghost ghost = new Ghost();
    readonly AppBar appbar = new AppBar();
    readonly DispatcherTimer poll, hideTimer, revealTimer, visibilityTimer;
    readonly Glass glass;
    IntPtr hwnd;
    MonitorInfo mon;
    N.RECT placed;
    double dpi = 1;
    bool gaming, userHidden, obscured, dragOver, nativeTray;
    string hotkeysFor;
    GlassPanel panel;
    DockItem panelItem;
    readonly DispatcherTimer pickerTimer;
    DockItem pickerTarget, hoverCandidate;
    GlassPanel picker;
    WindowPicker pickerContent;
    long hoverSince, awaySince;

    Settings S { get { return App.S; } }

    public Dock()
    {
        Title = "Liquid Dock";
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; AllowDrop = true; Topmost = S.AlwaysOnTop;

        Core = new DockCore(S) { Interactive = true, Light = Theme.Light };
        var view = new Surface(dc => { Core.Draw(dc); UpdateBlur(); });
        RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
        Content = view;
        anim = new Animator(Core.Step, view.InvalidateVisual);
        Core.Kick = anim.Kick;
        Core.Changed = App.Changed;
        Core.LayoutChanged = () => Dispatcher.BeginInvoke(new Action(Place));
        Core.DragBegan = it => ghost.Begin(it, Core.Size, Core.Light);
        Core.DragMoved = (it, u, v, remove) => ghost.MoveTo(ScreenPoint(u, v), remove);
        Core.DragEnded = poof => { if (poof) ghost.Poof(); else ghost.Hide(); UpdateHide(); };
        Core.SyncSpecs();
        Core.SnapAll();
        Core.Hide = new Anim(1) { T = 0 }; // slide in on start

        glass = Glass.Create(S.AlwaysOnTop);
        if (glass != null) new WindowInteropHelper(this).Owner = glass.Hwnd; // owned windows always sit above their owner
        Core.Blur = glass != null && Theme.Transparency;

        poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        poll.Tick += delegate { Poll(); };
        hideTimer = new DispatcherTimer();
        hideTimer.Tick += delegate
        {
            hideTimer.Stop();
            if (HideWanted() && !PointerNearDock()) SetHideTarget(true);
        };
        revealTimer = new DispatcherTimer();
        revealTimer.Tick += delegate { revealTimer.Stop(); if (HideWanted() && !gaming && !userHidden && PointerAtRevealEdge()) SetHideTarget(false); };
        visibilityTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(90) };
        visibilityTimer.Tick += delegate { VisibilityTick(); };

        pickerTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        pickerTimer.Tick += delegate { CheckPicker(); };

        SourceInitialized += delegate
        {
            hwnd = new WindowInteropHelper(this).Handle;
            N.AddExStyle(hwnd, N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Place();
            RegisterHotkeys();
            visibilityTimer.Start();
            Widgets.Changed += anim.Kick;
            UpdateHide();
            // Render before icon enumeration and widget discovery.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (App.IsQuitting) return;
                SyncTaskbar();
                Place();
                Poll();
                poll.Start();
                Widgets.Ensure(S.Items.Select(i => i.Kind));
            }));
        };
        DpiChanged += (s, e) => { dpi = e.NewDpi.DpiScaleX; Dispatcher.BeginInvoke(new Action(Place)); };
        IsVisibleChanged += delegate { SyncGlassWindow(); };

        MouseMove += (s, e) =>
        {
            double u, v;
            Core.ToUV(e.GetPosition(this), out u, out v);
            Core.PointerMove(u, v);
            TrackPicker(Core.HoverItem);
            string hint = Core.CursorHint(u, v);
            Cursor = hint == "ns" ? Cursors.SizeNS : hint == "we" ? Cursors.SizeWE : null;
        };
        MouseEnter += delegate
        {
            UpdateHide();
        };
        MouseLeave += delegate { Core.PointerLeave(); Cursor = null; UpdateHide(); };
        MouseLeftButtonDown += (s, e) =>
        {
            double u, v;
            Core.ToUV(e.GetPosition(this), out u, out v);
            Core.PointerDown(u, v);
            CaptureMouse();
            e.Handled = true;
        };
        MouseLeftButtonUp += (s, e) =>
        {
            double u, v;
            Core.ToUV(e.GetPosition(this), out u, out v);
            var it = Core.PointerUp(u, v);
            ReleaseMouseCapture();
            if (it != null) Click(it);
            UpdateHide();
            e.Handled = true;
        };
        LostMouseCapture += delegate { if (Core.Busy) Core.Cancel(); UpdateHide(); };
        MouseRightButtonUp += (s, e) =>
        {
            double u, v;
            Core.ToUV(e.GetPosition(this), out u, out v);
            ClosePicker();
            ShowMenu(Core.Hovering ? Core.HitItem(u, true) : null);
            e.Handled = true;
        };
        DragEnter += OnDragOver;
        DragEnter += delegate { ClosePicker(); };
        DragOver += OnDragOver;
        DragLeave += delegate { dragOver = false; Core.ExternalLeave(); UpdateHide(); };
        Drop += (s, e) =>
        {
            dragOver = false;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            double u, v;
            Core.ToUV(e.GetPosition(this), out u, out v);
            if (files != null) Core.ExternalDrop(files, u); else Core.ExternalLeave();
            e.Handled = true;
        };
    }

    // ---------- settings ----------
    public void RefreshLanguage()
    {
        if (panel != null) panel.Dismiss();
        ClosePicker();
        ghost.RefreshLanguage();
        if (hwnd != IntPtr.Zero) RegisterHotkeys();
        ApplySettings();
    }

    public void ApplySettings()
    {
        if (!S.HideTaskbar && nativeTray) SetNativeTray(false);
        Topmost = S.AlwaysOnTop;
        if (glass != null) glass.SetTopmost(S.AlwaysOnTop);
        Core.Light = Theme.Light;
        Core.Blur = glass != null && Theme.Transparency;
        if (S.Maximized != MaximizedMode.Hide) obscured = false;
        Core.SyncSpecs();
        Place();
        if (hwnd != IntPtr.Zero && hotkeysFor != S.ToggleHotkey + "|" + S.SettingsHotkey + "|" + S.LauncherHotkey) RegisterHotkeys();
        Widgets.Ensure(S.Items.Select(i => i.Kind));
        SyncTaskbar();
        UpdateHide();
        anim.Kick();
    }

    public void Shutdown()
    {
        visibilityTimer.Stop(); poll.Stop(); hideTimer.Stop(); revealTimer.Stop(); nativeTray = false;
        ClosePicker();
        appbar.Remove();
#if MANAGED_TRAY
        ManagedTray.Stop();
#endif
        Taskbar.Restore();
        if (hwnd != IntPtr.Zero) { N.UnregisterHotKey(hwnd, 1); N.UnregisterHotKey(hwnd, 2); N.UnregisterHotKey(hwnd, 3); }
        if (panel != null) panel.Close();
    }

    // ---------- placement ----------
    static int AlignPos(int lo, int hi, int len, Align a) { return a == Align.Start ? lo : a == Align.End ? hi - len : lo + (hi - lo - len) / 2; }
    static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(Math.Max(lo, hi), v)); }

    void Place()
    {
        if (hwnd == IntPtr.Zero) return;
        mon = Monitors.Find(S.Monitor);
        var pos = S.Pos(mon.Id);
        Core.Edge = pos.Edge; Core.Align = pos.Align;
        double k = mon.Scale;
        bool vert = Core.Vertical;
        N.RECT area = mon.Work;
        Core.Metrics((vert ? area.Height : area.Width) / k);
        if (S.Maximized == MaximizedMode.Reserve) area = appbar.Reserve(hwnd, pos.Edge, mon.Bounds, (int)Math.Ceiling(Core.ReserveThickness * k));
        else appbar.Remove();
        var ext = Core.Extent((vert ? area.Height : area.Width) / k);
        int along = (int)Math.Round(ext.Width * k), cross = (int)Math.Round(ext.Height * k), x, y, w, h;
        if (!vert) { w = along; h = cross; x = AlignPos(area.Left, area.Right, w, pos.Align); y = pos.Edge == Edge.Bottom ? area.Bottom - h : area.Top; }
        else { w = cross; h = along; y = AlignPos(area.Top, area.Bottom, h, pos.Align); x = pos.Edge == Edge.Left ? area.Left : area.Right - w; }
        x = Clamp(x + (int)Math.Round(pos.OffsetX * k), mon.Bounds.Left, mon.Bounds.Right - w);
        y = Clamp(y + (int)Math.Round(pos.OffsetY * k), mon.Bounds.Top, mon.Bounds.Bottom - h);
        Core.W = w / k; Core.H = h / k; Core.Dpi = k; Core.Measure();
        var r = new N.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
        if (!r.SameAs(placed))
        {
            placed = r;
            N.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, N.SWP_NOZORDER | N.SWP_NOACTIVATE);
            SyncGlassWindow();
        }
        anim.Kick();
    }

    void SyncGlassWindow()
    {
        if (glass == null || hwnd == IntPtr.Zero) return;
        N.RECT r;
        N.GetWindowRect(hwnd, out r);
        glass.Place(r, IsVisible);
    }

    void UpdateBlur()
    {
        if (glass != null) glass.Update(Core.GlassRect, Core.Radius, dpi, Core.GlassAlpha * S.Blur / 100, Core.Blur && Core.Hide.X < 0.999 && IsVisible);
    }

    Point ScreenPoint(double u, double v)
    {
        var p = Core.MapPoint(u, v);
        return new Point(placed.Left + p.X * dpi, placed.Top + p.Y * dpi);
    }

    N.RECT ToScreen(Rect r)
    {
        return new N.RECT { Left = placed.Left + (int)(r.Left * dpi), Top = placed.Top + (int)(r.Top * dpi), Right = placed.Left + (int)(r.Right * dpi), Bottom = placed.Top + (int)(r.Bottom * dpi) };
    }

    internal StartDockAnchor StartAnchor()
    {
        return mon == null || Core.ShownGlassRect.IsEmpty || Core.ShownGlassRect.Width <= 0 || Core.ShownGlassRect.Height <= 0 ?
            null : new StartDockAnchor(mon.Work, ToScreen(Core.ShownGlassRect), Core.Edge, mon.Scale, S.StartWidth, S.StartHeight, S.StartDockGap);
    }

    // ---------- polling: displays, theme, fullscreen, intellihide, running apps ----------
    void Poll()
    {
        var m = Monitors.Find(S.Monitor);
        if (mon == null || m.Id != mon.Id || !m.Work.SameAs(mon.Work) || !m.Bounds.SameAs(mon.Bounds) || m.Scale != mon.Scale) Place();
        if (Theme.Refresh()) App.Changed();

        VisibilityTick();
        poll.Interval = TimeSpan.FromSeconds(gaming ? 2.5 : 1);
        if (gaming) return; // gaming mode: no window scans while a game runs
        if (S.HideTaskbar && !userHidden && !StartOpen()) Taskbar.Hide();
        Core.SetRunning(Apps.Running());
        RunningChanged(Core.Groups);
    }

    bool Obscured()
    {
        IntPtr fg = N.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd || Apps.IsShell(fg) || !N.IsWindowVisible(fg) || N.IsIconic(fg)) return false;
        uint pid;
        N.GetWindowThreadProcessId(fg, out pid);
        if (pid == (uint)Process.GetCurrentProcess().Id) return false;
        N.RECT r;
        N.GetWindowRect(fg, out r);
        return r.Intersects(ToScreen(Core.ShownGlassRect));
    }

    void ApplyVisibility()
    {
        bool show = !gaming && !userHidden;
        Visibility = show ? Visibility.Visible : Visibility.Hidden;
        Widgets.Pause(!show);
        if (!show) ClosePicker();
        if (!show && panel != null) panel.Dismiss();
    }

    public void SetHidden(bool hidden) { userHidden = hidden; if (hidden) nativeTray = false; ApplyVisibility(); SyncTaskbar(); UpdateHide(); }

    // The taskbar comes back while the dock is hidden by the user, so there's always a way to launch apps.
    void SyncTaskbar() { if (S.HideTaskbar && !userHidden) Taskbar.Hide(); else Taskbar.Restore(); }
    static bool StartOpen() { return N.ClassOf(N.GetForegroundWindow()) == "Windows.UI.Core.CoreWindow"; } // Start/Search: let Explorer finish
    public void ToggleHidden() { SetHidden(!userHidden); }

    bool HideWanted() { return (S.AutoHide || obscured) && !Core.MenuOpen && !Core.Busy && !dragOver && panel == null && picker == null && !App.LauncherOpen && !nativeTray; }

    // MouseEnter/Leave alone is unreliable on a transparent, sliding WPF window.
    // Keep reveal/hide independent of pixel hit-testing and the slower running-app scan.
    bool PointerAtRevealEdge()
    {
        if (mon == null || Core.ShownGlassRect.IsEmpty) return false;
        N.POINT p; if (!N.GetCursorPos(out p)) return false;
        N.RECT r = ToScreen(Core.ShownGlassRect);
        N.RECT bounds = mon.Bounds;
        int edge = Math.Max(4, (int)Math.Ceiling(dpi * 5));
        int along = Math.Max(4, (int)Math.Ceiling(dpi * 8));
        if (p.X < bounds.Left || p.X >= bounds.Right || p.Y < bounds.Top || p.Y >= bounds.Bottom) return false;
        // Accept the actual dock strip too, e.g. when a visible taskbar reserves the work area.
        if (Core.Edge == Edge.Bottom) return (p.Y >= bounds.Bottom - edge || Math.Abs(p.Y - placed.Bottom + 1) <= edge) && p.X >= r.Left - along && p.X < r.Right + along;
        if (Core.Edge == Edge.Top) return (p.Y < bounds.Top + edge || Math.Abs(p.Y - placed.Top) <= edge) && p.X >= r.Left - along && p.X < r.Right + along;
        if (Core.Edge == Edge.Left) return (p.X < bounds.Left + edge || Math.Abs(p.X - placed.Left) <= edge) && p.Y >= r.Top - along && p.Y < r.Bottom + along;
        return (p.X >= bounds.Right - edge || Math.Abs(p.X - placed.Right + 1) <= edge) && p.Y >= r.Top - along && p.Y < r.Bottom + along;
    }

    bool PointerNearDock()
    {
        if (IsMouseOver || PointerAtRevealEdge()) return true;
        if (mon == null || Core.ShownGlassRect.IsEmpty || Core.Hide.X > 0.8) return false;
        N.POINT p; if (!N.GetCursorPos(out p)) return false;
        var r = ToScreen(Core.ShownGlassRect);
        int pad = Math.Max(3, (int)Math.Ceiling(7 * dpi));
        return p.X >= r.Left - pad && p.X < r.Right + pad && p.Y >= r.Top - pad && p.Y < r.Bottom + pad;
    }

    void SetHideTarget(bool hide)
    {
        double target = hide ? 1 : 0;
        if (Core.Hide.T == target) return;
        Core.Hide.T = target;
        if (hide) { Core.Hovering = false; Core.HoverItem = null; ClosePicker(); }
        anim.Kick();
    }

    void VisibilityTick()
    {
        if (hwnd == IntPtr.Zero || mon == null) return;
        bool g = S.HideInFullscreen && Apps.FullscreenOn(mon.Handle);
        if (g != gaming) { gaming = g; if (gaming && nativeTray) SetNativeTray(false); ApplyVisibility(); }
        if (gaming || userHidden) { hideTimer.Stop(); revealTimer.Stop(); return; }
        // Explorer owns dismissal of the actual overflow window. Track its visibility
        // instead of re-showing a second taskbar or stealing mouse focus.
        if (nativeTray && !NativeShellPanels.IsTrayOverflowOpen() && !NativeShellPanels.TrayHasFocus()) nativeTray = false;
        bool ob = S.Maximized == MaximizedMode.Hide && Obscured();
        obscured = ob;
        UpdateHide();
    }

    public void UpdateHide()
    {
        Core.RevealStrip = S.AutoHide || obscured;
        if (gaming || userHidden) { hideTimer.Stop(); revealTimer.Stop(); return; }
        if (!HideWanted())
        {
            hideTimer.Stop(); revealTimer.Stop(); SetHideTarget(false);
            return;
        }
        if (Core.Hide.T > 0.5)
        {
            hideTimer.Stop();
            if (PointerAtRevealEdge())
            {
                if (!revealTimer.IsEnabled) { revealTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, S.RevealDelay)); revealTimer.Start(); }
            }
            else revealTimer.Stop();
            return;
        }
        revealTimer.Stop();
        if (PointerNearDock()) hideTimer.Stop();
        else if (!hideTimer.IsEnabled)
        {
            hideTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, S.HideDelay)); hideTimer.Start();
        }
    }

    void SetNativeTray(bool open)
    {
        if (!open && !NativeShellPanels.IsTrayOverflowOpen()) { nativeTray = false; UpdateHide(); return; }
        if (open) SetHideTarget(false);
        try
        {
            bool ok = NativeShellPanels.SetTrayOverflow(open, S.HideTaskbar && !userHidden);
            nativeTray = NativeShellPanels.IsTrayOverflowOpen();
            if (open && !ok && !nativeTray)
                MessageBox.Show(this, Loc.T("Windows could not open hidden tray icons. Check that applications have icons in the hidden notification area."), Loc.T("System tray"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            SyncTaskbar();
            UpdateHide();
        }
    }

    void ToggleNativeTray() { ClosePanel(); ClosePicker(); SetNativeTray(!NativeShellPanels.IsTrayOverflowOpen()); }

    // ---------- hotkeys & window messages ----------
    void RegisterHotkeys()
    {
        N.UnregisterHotKey(hwnd, 1); N.UnregisterHotKey(hwnd, 2); N.UnregisterHotKey(hwnd, 3);
        HotkeyStatus = "";
        hotkeysFor = S.ToggleHotkey + "|" + S.SettingsHotkey + "|" + S.LauncherHotkey;
        Register(1, S.ToggleHotkey);
        Register(2, S.SettingsHotkey);
        Register(3, S.LauncherHotkey);
    }

    void Register(int id, string text)
    {
        int mods, vk;
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!Hotkey.TryParse(text, out mods, out vk)) HotkeyStatus += text + Loc.T(" isn't a valid shortcut. ");
        else if (!N.RegisterHotKey(hwnd, id, mods, vk)) HotkeyStatus += text + Loc.T(" is already used by another app. ");
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == N.WM_HOTKEY)
        {
            if (w.ToInt32() == 1) ToggleHidden();
            else if (w.ToInt32() == 3) App.ToggleLauncher();
            else if (w.ToInt32() == 2) App.OpenSettings(null);
            handled = true;
        }
        else if (msg == AppBar.Message)
        {
            if (w.ToInt32() == 1) Dispatcher.BeginInvoke(new Action(Place));      // ABN_POSCHANGED
            else if (w.ToInt32() == 2) Dispatcher.BeginInvoke(new Action(Poll));  // ABN_FULLSCREENAPP
        }
        else if (msg == N.WM_DISPLAYCHANGE || (msg == N.WM_SETTINGCHANGE && w.ToInt32() == 0x2F /* SPI_SETWORKAREA */))
            Dispatcher.BeginInvoke(new Action(Place));
        return IntPtr.Zero;
    }

    // ---------- clicks ----------
    void Click(DockItem it)
    {
        if (it.Kind != ItemKind.App) ClosePicker();
        switch (it.Kind)
        {
            case ItemKind.App: ClickApp(it); break;
            case ItemKind.Folder: OpenPanel(it, PanelContent.Stack(it.Spec, ClosePanel)); break;
            case ItemKind.Launcher: ClosePanel(); App.ToggleLauncher(); break;
            case ItemKind.SystemTray:
#if MANAGED_TRAY
                if (panelItem == it) { ClosePanel(); break; }
                if (ManagedTray.TryStart()) { ClosePicker(); OpenPanel(it, new ManagedTrayView(Core.Edge), ManagedTrayView.Look()); }
                else ToggleNativeTray(); // native overflow fallback when managed integration is unavailable
#else
                ToggleNativeTray();
#endif
                break;
            case ItemKind.Notifications: ClosePanel(); SetNativeTray(false); NativeShellPanels.OpenNotifications(); break;
            case ItemKind.Clock: OpenPanel(it, PanelContent.Clock()); break;
            case ItemKind.Battery: OpenPanel(it, PanelContent.Battery()); break;
            case ItemKind.Media: OpenPanel(it, PanelContent.Media()); break;
            case ItemKind.ControlCenter:
                if (panelItem == it) { ClosePanel(); break; }
                var cc = new ControlCenterView(ClosePanel);
                OpenPanel(it, cc, ControlCenterView.PanelLook(), cc.Back);
                break;
        }
    }

    void ClickApp(DockItem it)
    {
        ClosePanel();
        if (picker != null && pickerTarget == it) { picker.ActivateForInput(); return; }
        ClosePicker();
        if (!it.Running) { Launch(it); return; }
        if (it.Windows.Count > 1 && ShowPicker(it, false)) return;
        IntPtr fg = N.GetForegroundWindow();
        if (!it.Windows.Contains(fg)) Apps.Focus(it.Windows[0]);
        else N.ShowWindow(fg, N.SW_MINIMIZE);
    }

    static long PickerNow() { return Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency; }

    void TrackPicker(DockItem it)
    {
        if (it != null && (it.Kind != ItemKind.App || it.Windows.Count == 0 ||
            (it.Windows.Count == 1 && N.ClassOf(it.Windows[0]) != "CabinetWClass"))) it = null;
        if (it == hoverCandidate) return;
        hoverCandidate = it;
        hoverSince = PickerNow();
        if (it != null) pickerTimer.Start();
    }

    void CheckPicker()
    {
        long now = PickerNow();
        if (!IsVisible || Core.Busy || Core.MenuOpen || dragOver || panel != null)
        {
            ClosePicker();
            return;
        }
        if (picker != null)
        {
            if (pickerContent.MenuOpen) { awaySince = 0; return; }
            if (pickerTarget.Windows.Count == 0) { ClosePicker(); return; }
            if (!picker.IsActive && IsMouseOver && hoverCandidate != null && hoverCandidate != pickerTarget &&
                now - hoverSince >= 340)
            {
                var next = hoverCandidate;
                ClosePicker();
                ShowPicker(next, true);
                return;
            }
            if (picker.IsActive || picker.IsMouseOver || (IsMouseOver && Core.HoverItem == pickerTarget)) awaySince = 0;
            else
            {
                if (awaySince == 0) awaySince = now;
                if (now - awaySince >= 420) ClosePicker();
            }
            return;
        }
        if (!IsMouseOver || Core.HoverItem != hoverCandidate || hoverCandidate == null)
        {
            hoverCandidate = null;
            pickerTimer.Stop();
            return;
        }
        if (Mouse.LeftButton == MouseButtonState.Pressed || Core.Hide.X > 0.1)
        {
            hoverSince = now;
            return;
        }
        if (now - hoverSince >= 340 && !ShowPicker(hoverCandidate, true)) ClosePicker();
    }

    bool ShowPicker(DockItem item, bool hover)
    {
        if (mon == null || picker != null) return false;
        var list = WindowPicker.Snapshot(item.Windows);
        if (list.Count == 0 || (list.Count == 1 && hover && !list[0].Explorer)) return false;
        double room = mon.Work.Width / mon.Scale;
        if (Core.Edge == Edge.Left || Core.Edge == Edge.Right) room -= 95;
        var content = new WindowPicker(item.Name, list, ClosePicker, item.Icon, room);
        var style = new PanelStyle { Compact = true, Radius = 16, Tint = 0.56, Gap = 3, Padding = new Thickness(6) };
        var w = new GlassPanel(content, ToScreen(Core.PickerAnchorRect(item)), Core.Edge, mon, style, hover);
        picker = w; pickerTarget = item; pickerContent = content; awaySince = 0;
        Core.PickerOpen = true; anim.Kick();
        w.Done += () => { if (picker == w) ResetPicker(); };
        w.Show();
        if (!hover) w.ActivateForInput();
        pickerTimer.Start();
        UpdateHide();
        return true;
    }

    void ResetPicker()
    {
        if (pickerContent != null) pickerContent.DisposePicker();
        picker = null; pickerContent = null; pickerTarget = null; hoverCandidate = null;
        Core.PickerOpen = false; anim.Kick();
        pickerTimer.Stop();
        UpdateHide();
    }

    void ClosePicker()
    {
        var w = picker;
        if (w == null && hoverCandidate == null) return;
        ResetPicker();
        if (w != null) w.Dismiss();
    }

    void Launch(DockItem it)
    {
        try
        {
            Shell.Launch(it.Path);
            if (!it.Running && S.Bounce && S.Animations) { it.Bounce = 0; anim.Kick(); }
        }
        catch (Exception e) { MessageBox.Show(Loc.T("Couldn't open ") + it.Name + ".\n\n" + e.Message, "Liquid Dock", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void OpenPanel(DockItem it, FrameworkElement content, PanelStyle style = null, Func<bool> back = null)
    {
        if (panel != null)
        {
            bool same = panelItem == it;
            panel.Dismiss();
            if (same) return;
        }
        var p = new GlassPanel(content, ToScreen(Core.ItemRect(it)), Core.Edge, mon, style) { Back = back };
        panel = p; panelItem = it;
        p.Done += () => { if (panel == p) { panel = null; panelItem = null; UpdateHide(); } };
        p.Show();
        p.Activate();
        UpdateHide();
    }

    void ClosePanel() { if (panel != null) panel.Dismiss(); }

    // ---------- drops from Explorer ----------
    void OnDragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = DragDropEffects.Link; // never Move: Explorer would delete the source file
        dragOver = true;
        hideTimer.Stop();
        Core.Hide.T = 0;
        double u, v;
        Core.ToUV(e.GetPosition(this), out u, out v);
        Core.ExternalOver(u);
    }

    // ---------- menu ----------
    static MenuItem Add(ItemsControl parent, string header, Action click, bool check = false)
    {
        var mi = new MenuItem { Header = header, IsChecked = check };
        if (click != null) mi.Click += delegate { click(); };
        parent.Items.Add(mi);
        return mi;
    }

    void Remove(DockItem it) { if (it.Spec != null) { S.Items.Remove(it.Spec); App.Changed(); } }

    void EndApplication(string name, IList<IntPtr> windows)
    {
        var targets = EndTask.ForWindows(windows);
        if (targets.Count == 0)
        {
            MessageBox.Show(this, Loc.T("No eligible app process is running. Shared Windows processes are not ended."),
                Loc.T("End task"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var answer = MessageBox.Show(this,
            Loc.F("Force close “{0}”? This ends the selected app process and may close all of its windows. Unsaved changes may be lost.", name),
            Loc.T("End task"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        int failed = targets.Count(target => !EndTask.TryEnd(target));
        if (failed > 0)
            MessageBox.Show(this, Loc.F("Could not end {0} of {1} processes. They may have already closed, or Windows denied access.", failed, targets.Count),
                Loc.T("End task"), MessageBoxButton.OK, MessageBoxImage.Warning);
        Poll();
    }

    internal static async System.Threading.Tasks.Task<bool> ConfirmRestart(Func<bool> confirm, Func<System.Threading.Tasks.Task<bool>> restart)
    {
        if (!confirm()) return true;
        return await restart();
    }

    async void RestartExplorer()
    {
        string title = Loc.T("Restart Explorer…");
        try
        {
            var shell = EndTask.CurrentShell();
            if (shell != null && await ConfirmRestart(() => MessageBox.Show(this,
                Loc.T("Explorer windows may close and the taskbar may briefly disappear. Restart Explorer?"),
                title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes,
                () => EndTask.RestartShell(shell))) return;
        }
        catch (Exception e) { Store.Log("Explorer restart: " + e.Message); }
        MessageBox.Show(this, Loc.T("Open Task Manager (Ctrl+Shift+Esc) and restart Windows Explorer. If missing, run explorer.exe via Run new task."),
            title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void ShowMenu(DockItem it)
    {
        var m = new ContextMenu { PlacementTarget = this };
        if (it != null)
        {
            switch (it.Kind)
            {
                case ItemKind.App:
                    if (it.Running)
                    {
                        foreach (var h in it.Windows.Take(12))
                        {
                            var hw = h;
                            string t = N.WindowText(hw);
                            Add(m, t.Length > 60 ? t.Substring(0, 57) + "…" : t, () => Apps.Focus(hw));
                        }
                        m.Items.Add(new Separator());
                    }
                    Add(m, it.Running && !it.Keys.Contains(Apps.SettingsApplicationPath) ? Loc.T("New Window") : Loc.T("Open"), () =>
                    {
                        if (it.Running && it.Keys.Contains(Apps.SettingsApplicationPath)) Apps.Focus(it.Windows[0]);
                        else Launch(it);
                    });
                    Add(m, Loc.T("Keep in Dock"), () =>
                    {
                        if (it.Pinned) S.Items.Remove(it.Spec);
                        else S.Items.Add(new ItemSpec { Kind = ItemKind.App, Path = it.Path });
                        App.Changed();
                    }, it.Pinned);
                    if (Shell.IsFile(it.Path)) Add(m, Loc.T("Show in File Explorer"), () => Process.Start("explorer.exe", "/select,\"" + it.Path + "\""));
                    var wins = it.Windows.ToList();
                    if (wins.Count > 0) Add(m, wins.Count > 1 ? Loc.F("Close {0} windows", wins.Count) : Loc.T("Quit"), () => { foreach (var h in wins) N.PostMessage(h, N.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); });
                    if (it.Keys.Contains(EndTask.Explorer))
                        Add(m, Loc.T("Restart Explorer…"), () => Dispatcher.BeginInvoke(new Action(RestartExplorer)));
                    else if (!it.Keys.Contains(Apps.SettingsApplicationPath) && EndTask.ForWindows(wins).Count > 0)
                        Add(m, Loc.T("End task…"), () => Dispatcher.BeginInvoke(new Action(() => EndApplication(it.Name, wins))));
                    break;
                case ItemKind.Folder:
                    Add(m, Loc.T("Open"), () => Click(it));
                    Add(m, Loc.T("Edit in Settings…"), () => App.OpenSettings("Items"));
                    Add(m, Loc.T("Remove from Dock"), () => Remove(it));
                    break;
                case ItemKind.Divider:
                    Add(m, Loc.T("Show Line"), () => { it.Spec.Line = !it.Spec.Line; App.Changed(); }, it.Spec.Line);
                    Add(m, Loc.T("Remove Divider"), () => Remove(it));
                    break;
                case ItemKind.ControlCenter:
                    Add(m, Loc.T("Open"), () => Click(it));
                    Add(m, Loc.T("Edit Controls…"), () => App.OpenSettings("Control Center"));
                    Add(m, Loc.T("Remove from Dock"), () => Remove(it));
                    break;
                case ItemKind.Media:
                    Add(m, Widgets.Playing ? Loc.T("Pause") : Loc.T("Play"), Widgets.PlayPause);
                    Add(m, Loc.T("Next Track"), Widgets.Next);
                    Add(m, Loc.T("Previous Track"), Widgets.Previous);
                    Add(m, Loc.T("Remove from Dock"), () => Remove(it));
                    break;
                default:
                    Add(m, Loc.T("Open"), () => Click(it));
                    Add(m, Loc.T("Remove from Dock"), () => Remove(it));
                    break;
            }
            m.Items.Add(new Separator());
        }
        Add(m, Loc.T("Dock Settings…"), () => App.OpenSettings(null));
        m.Items.Add(new Separator());
        Add(m, Loc.T("Hide Dock") + (S.ToggleHotkey != "" ? "   (" + S.ToggleHotkey + ")" : ""), ToggleHidden);
        Add(m, Loc.T("Quit Liquid Dock"), App.Quit);
        m.Closed += delegate { Core.MenuOpen = false; anim.Kick(); UpdateHide(); };
        Core.MenuOpen = true;
        anim.Kick();
        App.Popup(m);
    }
}

// Floating copy of an icon while it is dragged; "poofs" when dropped off the dock.
class Ghost : Window
{
    class TileHost : FrameworkElement
    {
        public DockItem Item;
        public bool Light;
        protected override void OnRender(DrawingContext dc)
        {
            if (Item != null) DockCore.DrawTile(dc, Item, new Rect(0, 0, ActualWidth, ActualHeight), Light, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
    }

    readonly TileHost tile = new TileHost();
    readonly Border tag;
    readonly ScaleTransform zoom = new ScaleTransform(1, 1);
    IntPtr hwnd;
    double size;

    public void RefreshLanguage() { ((TextBlock)tag.Child).Text = Loc.T("Remove"); }

    public Ghost()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ShowActivated = false; IsHitTestVisible = false; ResizeMode = ResizeMode.NoResize;
        tag = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 3), Margin = new Thickness(0, 0, 0, 6),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x2A, 0x2A, 0x2D)), HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Hidden, Child = new TextBlock { Text = Loc.T("Remove"), Foreground = Brushes.White, FontSize = 12 }
        };
        var panel = new StackPanel { RenderTransform = zoom, RenderTransformOrigin = new Point(0.5, 0.7) };
        panel.Children.Add(tag); panel.Children.Add(tile);
        Content = panel;
        RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.HighQuality);
        SourceInitialized += delegate
        {
            hwnd = new WindowInteropHelper(this).Handle;
            N.AddExStyle(hwnd, N.WS_EX_TRANSPARENT | N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE);
        };
    }

    public void Begin(DockItem it, double size, bool light)
    {
        this.size = size;
        tile.Item = it; tile.Light = light; tile.Width = tile.Height = size;
        tile.InvalidateVisual();
        Width = Math.Max(size, 90); Height = size + 30;
        BeginAnimation(OpacityProperty, null); Opacity = 0.92;
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null); zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Show();
    }

    public void MoveTo(Point screenPx, bool remove)
    {
        if (hwnd == IntPtr.Zero) return;
        double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        N.SetWindowPos(hwnd, IntPtr.Zero, (int)(screenPx.X - Width * k / 2), (int)(screenPx.Y - (Height - size / 2) * k), 0, 0, N.SWP_NOSIZE | N.SWP_NOZORDER | N.SWP_NOACTIVATE);
        tag.Visibility = remove ? Visibility.Visible : Visibility.Hidden;
        tile.Opacity = remove ? 0.55 : 1;
    }

    public void Poof()
    {
        if (!App.S.Animations) { Hide(); return; }
        var d = new Duration(TimeSpan.FromMilliseconds(220));
        var fade = new DoubleAnimation(0, d);
        fade.Completed += delegate { Hide(); };
        BeginAnimation(OpacityProperty, fade);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.6, d));
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.6, d));
    }
}
