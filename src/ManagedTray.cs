#if MANAGED_TRAY
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ManagedShell.Common.Helpers;
using ManagedShell.Interop;
using ManagedShell.WindowsTray;

static class ManagedTray
{
#if EXPERIMENTAL_MANAGED_TRAY
    internal const string Flag = "--experimental-native-tray";
#endif
    internal static NotificationArea Area;
    static TrayService service;
#if EXPERIMENTAL_MANAGED_TRAY
    public static bool Confirm()
    {
        if (!ExplorerIsOnlyTray()) return false;
        return MessageBox.Show("Experimental system tray: applications will temporarily re-register their real notification icons. A missing icon may require restarting its own app. Explorer will not be restarted. Continue only in the test VM?", "Liquid Dock experimental tray", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
#endif
    static bool attempted;
    public static bool TryStart()
    {
        if (Area != null) return true;
        if (attempted || App.IsQuitting) return false;
        // Another tray host or an unavailable Explorer must never be overridden.
        if (!ExplorerIsOnlyTray()) return false;
        attempted = true;
        try
        {
            service = new TrayService();
            Area = new NotificationArea(NotificationArea.DEFAULT_PINNED, service, new ExplorerTrayService());
            Area.Initialize();
            if (!Area.IsFailed && Area.Handle != IntPtr.Zero) return true;
        }
        catch (Exception e) { Store.Log("managed tray init: " + e); }
        Stop();
        return false;
    }
    public static void RetryIfExplorerWasNotReady()
    {
        if (!attempted && Area == null) TryStart();
    }
    public static void Stop()
    {
        var a = Area; var s = service; Area = null; service = null;
        try
        {
            if (a != null && !a.IsFailed && a.Handle != IntPtr.Zero) a.Dispose();
            else if (s != null && OwnTrayExists()) s.Dispose();
        }
        catch (Exception e)
        {
            Store.Log("managed tray shutdown: " + e);
            // An exception partway through NotificationArea.Dispose must not leave our tray HWND.
            try { if (s != null && OwnTrayExists()) s.Dispose(); }
            catch (Exception cleanup) { Store.Log("managed tray forced cleanup: " + cleanup); }
        }
    }
        delegate bool EnumProc(IntPtr hwnd, IntPtr param);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder b, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        static void ForTrayWindows(Action<uint> action)
        {
            EnumWindows((h, l) =>
            {
                var name = new StringBuilder(128);
                if (GetClassName(h, name, name.Capacity) > 0 && name.ToString() == "Shell_TrayWnd")
                {
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (pid != 0) action(pid);
                }
                return true;
            }, IntPtr.Zero);
        }

        static bool ExplorerIsOnlyTray()
        {
            int count = 0; bool explorer = true;
            ForTrayWindows(pid =>
            {
                count++;
                try { using (var p = Process.GetProcessById((int)pid)) explorer &= String.Equals(p.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase); }
                catch { explorer = false; }
            });
            return count == 1 && explorer;
        }

        static bool OwnTrayExists()
        {
            uint own;
            using (var process = Process.GetCurrentProcess()) own = (uint)process.Id;
            bool found = false;
            ForTrayWindows(pid => { if (pid == own) found = true; });
            return found;
        }

}
// Derived from the dock profile by default; independent overrides are stored in the experimental profile.
sealed class TrayPanelMetrics
{
    public double Icon, Cell, Padding, Radius, Opacity, Blur;
    public int Columns;
    public bool GlassInherited;
    public TrayPanelMetrics(Settings s)
    {
        double k = (s.TrayInheritLayout ? s.Scale : s.TrayPanelScale) / 100;
        Icon = k * (s.TrayInheritLayout ? Math.Max(16, Math.Min(44, s.IconSize * 24 / 54)) : s.TrayPanelIconSize);
        double spacing = k * (s.TrayInheritLayout ? s.Spacing : s.TrayPanelSpacing);
        Cell = Icon + spacing + 8 * k;
        Padding = k * (s.TrayInheritLayout ? (s.PaddingX + s.PaddingY) / 2 : s.TrayPanelPadding);
        Columns = (int)Math.Round(s.TrayPanelColumns);
        Radius = k * (s.TrayInheritGlass ? s.CornerRadius : s.TrayPanelRadius);
        Opacity = (s.TrayInheritGlass ? s.TintOpacity : s.TrayPanelOpacity) / 100;
        Blur = (s.TrayInheritGlass ? s.Blur : s.TrayPanelBlur) / 100;
        GlassInherited = s.TrayInheritGlass;
    }
}
sealed class TrayDismissPolicy
{
    public const long LeaveGraceMs = 450, CallbackGraceMs = 700;
    long outsideSince = -1, clickAt = -10000;
    public void Callback(long now) { clickAt = now; outsideSince = -1; }
    public bool InCallbackGrace(long now) { return now - clickAt <= CallbackGraceMs; }
    public bool Tick(long now, bool inside, bool menu, bool outsidePress, bool focusChanged, bool escape)
    {
        if (escape || outsidePress || (focusChanged && !menu && !InCallbackGrace(now))) return true;
        if (inside || menu || InCallbackGrace(now)) { outsideSince = -1; return false; }
        if (outsideSince < 0) outsideSince = now;
        return now - outsideSince >= LeaveGraceMs;
    }
}
// Keeps a tray open across real icon callbacks and native menus, but watches actual
// screen-space card bounds instead of the transparent fluid panel's enormous HWND.
sealed class TrayPanelWatcher : IDisposable
{
    readonly FrameworkElement card;
    readonly N.RECT anchor;
    readonly Action dismiss;
    readonly System.Windows.Threading.DispatcherTimer timer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly TrayDismissPolicy policy = new TrayDismissPolicy();
    readonly int[] keys = { 1, 2, 4, 0x1B };
    readonly bool[] previous = new bool[4];
    IntPtr foreground;
    uint callbackPid;
    bool rightClick, disposed;
    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        public int cbSize; public uint flags;
        public IntPtr active, focus, capture, menuOwner, moveSize, caret;
        public N.RECT caretRect;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int index);
    public TrayPanelWatcher(FrameworkElement card, N.RECT anchor, Action dismiss)
    {
        this.card = card; this.anchor = anchor; this.dismiss = dismiss;
        foreground = N.GetForegroundWindow();
        for (int i = 0; i < keys.Length; i++) previous[i] = N.GetAsyncKeyState(keys[i]) < 0;
        timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += Tick;
        timer.Start();
    }
    public void Callback(IntPtr h, MouseButton button)
    {
        uint pid; N.GetWindowThreadProcessId(h, out pid);
        callbackPid = pid;
        rightClick = button == MouseButton.Right;
        policy.Callback(clock.ElapsedMilliseconds);
    }
    static bool In(N.RECT r, N.POINT p, int pad)
    {
        return p.X >= r.Left - pad && p.X < r.Right + pad && p.Y >= r.Top - pad && p.Y < r.Bottom + pad;
    }
    bool InCard(N.POINT p)
    {
        if (!card.IsLoaded || card.ActualWidth <= 0 || card.ActualHeight <= 0) return false;
        try {
            Point a = card.PointToScreen(new Point(0, 0)), b = card.PointToScreen(new Point(card.ActualWidth, card.ActualHeight));
            return In(new N.RECT { Left = (int)Math.Min(a.X,b.X), Top = (int)Math.Min(a.Y,b.Y), Right = (int)Math.Max(a.X,b.X), Bottom = (int)Math.Max(a.Y,b.Y) }, p, 6);
        } catch (InvalidOperationException) { return false; }
    }
    uint Owner(IntPtr h) { uint id; N.GetWindowThreadProcessId(h, out id); return id; }
    bool NativeMenuActive(IntPtr fg)
    {
        if (callbackPid == 0) return false;
        var info = new GuiThreadInfo { cbSize = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        if (!GetGUIThreadInfo(0, ref info) || (info.flags & 0x1C) == 0) return false;
        return Owner(info.menuOwner) == callbackPid || Owner(fg) == callbackPid;
    }
    bool OverCallbackMenu(N.POINT p)
    {
        if (callbackPid == 0 || !rightClick) return false;
        IntPtr target = N.WindowFromPoint(p);
        if (target == IntPtr.Zero) return false;
        IntPtr root = GetAncestor(target, 2);
        if (root == IntPtr.Zero) root = target;
        if (Owner(root) != callbackPid && Owner(target) != callbackPid) return false;
        if (N.ClassOf(target) == "#32768" || N.ClassOf(root) == "#32768") return true;
        // WinForms/WPF custom menus are top-level popup tool windows. Never treat the
        // callback owner's ordinary application window as a protected tray menu.
        int style = GetWindowLong(root, -16), ex = GetWindowLong(root, -20);
        return (style & unchecked((int)0x80000000)) != 0 && (ex & (0x80 | 0x08000000)) != 0;
    }
    void Tick(object sender, EventArgs e)
    {
        if (disposed || !card.IsLoaded) return;
        N.POINT p; if (!N.GetCursorPos(out p)) return;
        IntPtr fg = N.GetForegroundWindow();
        bool inside = InCard(p) || In(anchor, p, 6);
        bool overMenu = OverCallbackMenu(p), menu = NativeMenuActive(fg) || overMenu;
        bool pressed = false, esc = false;
        for (int i = 0; i < keys.Length; i++)
        {
            bool down = N.GetAsyncKeyState(keys[i]) < 0;
            if (down && !previous[i]) { if (i == 3) esc = true; else pressed = true; }
            previous[i] = down;
        }
        // Ignore focus acquisition by our own popup or dock during the opening click.
        bool newForeground = fg != IntPtr.Zero && foreground != fg &&
            Owner(fg) != (uint)Process.GetCurrentProcess().Id;
        foreground = fg;
        if (policy.Tick(clock.ElapsedMilliseconds, inside, menu, pressed && !inside && !overMenu && !menu, newForeground, esc))
        { Dispose(); dismiss(); }
    }
    public void Dispose() { if (disposed) return; disposed = true; timer.Stop(); timer.Tick -= Tick; }
}
sealed class ManagedTrayView : Border
{
    readonly NotificationArea area;
    readonly Edge edge;
    readonly TrayPanelMetrics metrics;
    internal Action<IntPtr, MouseButton> Interacting = delegate { };
    public ManagedTrayView(Edge dockEdge)
    {
        area = ManagedTray.Area;
        edge = dockEdge;
        metrics = new TrayPanelMetrics(App.S);
        Width = metrics.Columns * metrics.Cell + 18;
        var icons = new ItemsControl { ItemsSource = area.AllIcons, ItemTemplate = IconTemplate(), HorizontalAlignment = HorizontalAlignment.Center };
        var wrap = new FrameworkElementFactory(typeof(WrapPanel));
        wrap.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
        wrap.SetValue(WrapPanel.ItemWidthProperty, metrics.Cell);
        wrap.SetValue(WrapPanel.ItemHeightProperty, metrics.Cell);
        icons.ItemsPanel = new ItemsPanelTemplate(wrap);
        var scroll = new ScrollViewer { MaxHeight = Math.Min(380, 4 * metrics.Cell), MinHeight = metrics.Cell, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = icons };
        Child = scroll;
        AutomationProperties.SetName(this, Loc.T("System tray"));
        AutomationProperties.SetAutomationId(this, "ManagedTrayPanel");
        Loaded += delegate { UpdatePlacement(); };
        SizeChanged += delegate { UpdatePlacement(); };
        Unloaded += delegate { icons.ItemsSource = null; };
    }
    public static PanelStyle Look()
    {
        var m = new TrayPanelMetrics(App.S);
        return new PanelStyle { Radius = m.Radius, Tint = 0, OpacityOverride = m.GlassInherited ? (double?)null : m.Opacity,
            BlurStrength = m.Blur, Padding = new Thickness(m.Padding), Compact = true, Fluid = true };
    }
    NativeMethods.ABEdge EdgeForDock()
    {
        switch (edge) {
            case Edge.Top: return NativeMethods.ABEdge.ABE_TOP;
            case Edge.Left: return NativeMethods.ABEdge.ABE_LEFT;
            case Edge.Right: return NativeMethods.ABEdge.ABE_RIGHT;
            default: return NativeMethods.ABEdge.ABE_BOTTOM;
        }
    }
        DataTemplate IconTemplate()
        {
            var cell = new FrameworkElementFactory(typeof(Border));
            cell.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            cell.SetValue(Border.CornerRadiusProperty, new CornerRadius(Math.Min(14, metrics.Radius / 2)));
            cell.SetValue(Border.MarginProperty, new Thickness(2));
            cell.SetValue(Border.CursorProperty, Cursors.Hand);
            cell.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Title"));
            cell.SetBinding(AutomationProperties.NameProperty, new Binding("Title"));
            var image = new FrameworkElementFactory(typeof(Image));
            image.SetBinding(Image.SourceProperty, new Binding("Icon"));
            image.SetBinding(AutomationProperties.NameProperty, new Binding("Title"));
            image.SetValue(AutomationProperties.AutomationIdProperty, "NativeTrayIconImage");
            image.SetValue(Image.WidthProperty, metrics.Icon);
            image.SetValue(Image.HeightProperty, metrics.Icon);
            image.SetValue(Image.StretchProperty, Stretch.Uniform);
            image.SetValue(Image.IsHitTestVisibleProperty, false);
            cell.AppendChild(image);

            cell.AddHandler(Mouse.MouseEnterEvent, new MouseEventHandler(Enter));
            cell.AddHandler(Mouse.MouseLeaveEvent, new MouseEventHandler(Leave));
            cell.AddHandler(Mouse.MouseMoveEvent, new MouseEventHandler(Move));
            cell.AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler(Down));
            cell.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler(Up));
            return new DataTemplate(typeof(NotifyIcon)) { VisualTree = cell };
        }

        static NativeMethods.Rect ElementRect(FrameworkElement element)
        {
            // NativeMethods.Rect follows Win32 RECT: use absolute screen pixels.
            Point a = element.PointToScreen(new Point(0, 0));
            Point b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return new NativeMethods.Rect { Left = (int)a.X, Top = (int)a.Y, Right = (int)b.X, Bottom = (int)b.Y };
        }

        void UpdatePlacement()
        {
            if (!IsLoaded || !IsVisible) return;
            area.SetTrayHostSizeData(new TrayHostSizeData { edge = EdgeForDock(), rc = ElementRect(this) });
        }

        void WithIcon(object sender, Action<NotifyIcon, Border> act)
        {
            var cell = sender as Border;
            var icon = cell == null ? null : cell.DataContext as NotifyIcon;
            if (icon == null) return;
            // A disappearing app must not throw through WPF's input dispatcher.
            try { act(icon, cell); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        void Enter(object sender, MouseEventArgs e)
        {
            WithIcon(sender, (icon, cell) =>
            {
                cell.SetResourceReference(Border.BackgroundProperty, "Hover");
                icon.Placement = ElementRect(cell);
                icon.IconMouseEnter(MouseHelper.GetCursorPositionParam());
            });
            e.Handled = true;
        }

        void Leave(object sender, MouseEventArgs e)
        {
            WithIcon(sender, (icon, cell) =>
            {
                cell.Background = Brushes.Transparent;
                icon.IconMouseLeave(MouseHelper.GetCursorPositionParam());
            });
            e.Handled = true;
        }

        void Move(object sender, MouseEventArgs e)
        {
            WithIcon(sender, (icon, cell) => icon.IconMouseMove(MouseHelper.GetCursorPositionParam()));
            e.Handled = true;
        }

        void Down(object sender, MouseButtonEventArgs e)
        {
            // No simulated global click: the actual icon's callback receives the input,
            // following the library's documented mouse-down/up/version handling.
            var button = e.ChangedButton;
            if (button != MouseButton.Left && button != MouseButton.Right && button != MouseButton.Middle) return;
            WithIcon(sender, (icon, cell) =>
            {
                icon.Placement = ElementRect(cell);
                UpdatePlacement();
                Interacting(icon.HWnd, button);
                icon.IconMouseDown(button, MouseHelper.GetCursorPositionParam(), System.Windows.Forms.SystemInformation.DoubleClickTime);
            });
            e.Handled = true;
        }

        void Up(object sender, MouseButtonEventArgs e)
        {
            var button = e.ChangedButton;
            if (button != MouseButton.Left && button != MouseButton.Right && button != MouseButton.Middle) return;
            WithIcon(sender, (icon, cell) =>
            {
                icon.Placement = ElementRect(cell);
                UpdatePlacement();
                Interacting(icon.HWnd, button);
                icon.IconMouseUp(button, MouseHelper.GetCursorPositionParam(), System.Windows.Forms.SystemInformation.DoubleClickTime);
            });
            e.Handled = true;
        }

}
#endif
