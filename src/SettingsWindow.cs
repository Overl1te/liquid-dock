// The Settings window: Apple-style sidebar + pages, live preview, items editor, presets.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

// The dock drawn over a sample wallpaper; interactive previews edit the real settings.
class DockPreview : FrameworkElement
{
    public readonly DockCore Core;
    readonly Animator anim;
    double scale = 1;
    static ImageSource[] walls = new ImageSource[4]; // light, light blurred, dark, dark blurred

    public DockPreview(Settings s, bool interactive)
    {
        Core = new DockCore(s) { Interactive = interactive, DrawDragged = true, Blur = true };
        anim = new Animator(Core.Step, InvalidateVisual);
        Core.Kick = anim.Kick;
        Core.Changed = interactive ? (Action)App.Changed : delegate { };
        Core.SyncSpecs();
        Core.SnapAll();
        if (App.Dock != null) Core.SetRunning(App.Dock.Core.Groups);
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Action changed = () => { Core.SyncSpecs(); InvalidateVisual(); };
        Action<List<AppGroup>> running = g => Core.SetRunning(g);
        Loaded += delegate { App.SettingsChanged += changed; if (App.Dock != null) App.Dock.RunningChanged += running; };
        Unloaded += delegate { App.SettingsChanged -= changed; if (App.Dock != null) App.Dock.RunningChanged -= running; anim.Stop(); };
        if (!interactive) return;
        MouseMove += (o, e) =>
        {
            double u, v;
            Core.ToUV(Scaled(e), out u, out v);
            Core.PointerMove(u, v);
            string hint = Core.CursorHint(u, v);
            Cursor = hint == "ns" ? Cursors.SizeNS : hint == "we" ? Cursors.SizeWE : null;
        };
        MouseLeave += delegate { Core.PointerLeave(); };
        MouseLeftButtonDown += (o, e) => { double u, v; Core.ToUV(Scaled(e), out u, out v); Core.PointerDown(u, v); CaptureMouse(); e.Handled = true; };
        MouseLeftButtonUp += (o, e) => { double u, v; Core.ToUV(Scaled(e), out u, out v); Core.PointerUp(u, v); ReleaseMouseCapture(); e.Handled = true; };
        LostMouseCapture += delegate { if (Core.Busy) Core.Cancel(); };
    }

    Point Scaled(MouseEventArgs e) { var p = e.GetPosition(this); return new Point(p.X / scale, p.Y / scale); }

    public static ImageSource Wall(bool light, bool blurred)
    {
        int i = (light ? 0 : 2) + (blurred ? 1 : 0);
        if (walls[i] != null) return walls[i];
        const int w = 1200, h = 420;
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h))); // keeps the drawing's bounds exactly w × h
            var bg = new LinearGradientBrush(light ? Color.FromRgb(0x9C, 0xC6, 0xE6) : Color.FromRgb(0x0E, 0x1E, 0x4A), light ? Color.FromRgb(0x3F, 0x7F, 0xD9) : Color.FromRgb(0x1D, 0x4F, 0xB5), 20);
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF), Color.FromArgb(0, 0xFF, 0xFF, 0xFF)), null, new Point(820, 160), 380, 220);
            var band = new StreamGeometry();
            using (var ctx = band.Open())
            {
                ctx.BeginFigure(new Point(-40, 300), true, true);
                ctx.BezierTo(new Point(300, 260), new Point(520, 40), new Point(760, -40), true, true);
                ctx.LineTo(new Point(-40, -40), true, true);
            }
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x0B, 0x3B, 0xC8), Color.FromRgb(0x2F, 0x6B, 0xF0), 45), new Pen(new SolidColorBrush(Color.FromArgb(0xD0, 0xE8, 0xF0, 0xFF)), 6), band);
            dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(0x70, 0x6A, 0x8B, 0xFF), Color.FromArgb(0, 0x6A, 0x8B, 0xFF)), null, new Point(260, 380), 300, 160);
        }
        var img = new Image { Source = new DrawingImage(g), Width = w + 160, Height = h + 160, Stretch = Stretch.Fill };
        if (blurred) img.Effect = new BlurEffect { Radius = 46, KernelType = KernelType.Gaussian };
        var host = new Canvas { Width = w, Height = h, ClipToBounds = true };
        Canvas.SetLeft(img, -80); Canvas.SetTop(img, -80);
        host.Children.Add(img);
        host.Measure(new Size(w, h)); host.Arrange(new Rect(0, 0, w, h));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        rtb.Freeze();
        return walls[i] = rtb;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;
        bool light = Theme.Light;
        dc.DrawImage(Wall(light, false), new Rect(0, 0, w, h));
        Core.Light = light; Core.Edge = Edge.Bottom; Core.Align = Align.Center; Core.Dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Core.Metrics(100000);
        double along = Core.BaseLength() + Core.Size * (Core.Peak - 1) * 1.2 + 2 * Core.EdgeOff + 24;
        double cross = Core.EdgeOff + Core.Thick + Core.Size * (Core.Peak - 1) + 40;
        scale = Math.Min(1, Math.Min(w / along, h / cross));
        Core.W = w / scale; Core.H = h / scale;
        Core.Metrics(Core.W);
        dc.PushTransform(new ScaleTransform(scale, scale));
        Core.Measure();
        if (Core.S.Blur > 0)
        {
            dc.PushClip(new RectangleGeometry(Core.GlassRect, Core.Radius, Core.Radius));
            dc.PushOpacity(Core.S.Blur / 100 * Core.GlassAlpha);
            dc.DrawImage(Wall(light, true), new Rect(0, 0, Core.W, Core.H));
            dc.Pop(); dc.Pop();
        }
        Core.Draw(dc);
        dc.Pop();
    }
}

class SettingsWindow : Window
{
    const double M = 22, R = 18;
    static readonly Settings ChromeLook = new Settings { TintOpacity = 30, Reflection = 45, Border = 60, Shadow = 75 };

    class RowInfo { public FrameworkElement El, Sep; public string Text; }
    class Card { public FrameworkElement Header; public Border Box; public StackPanel Stack; public List<RowInfo> Rows = new List<RowInfo>(); }
    class Page
    {
        public string Name, Glyph; public Color Color; public bool Preview;
        public StackPanel Body; public TextBlock Heading; public RadioButton Nav;
        public List<Card> Cards = new List<Card>();
    }

    readonly Glass glass;
    readonly GlassBackdrop backdrop;
    readonly StackPanel nav = new StackPanel(), host = new StackPanel();
    readonly TextBox search = new TextBox();
    readonly TextBlock pageTitle = new TextBlock(), noResults = new TextBlock();
    readonly Border previewCard;
    readonly ScrollViewer scroller;
    readonly List<Page> pages = new List<Page>();
    readonly List<Action> refresh = new List<Action>();
    IntPtr hwnd;
    internal IntPtr DockWindowHandle { get { return hwnd; } }
    Page current;
    bool syncing, moving;
    N.POINT moveStart;
    N.RECT moveOrigin;

    Settings S { get { return App.S; } }

    public SettingsWindow()
    {
        Title = Loc.T("Liquid Dock Settings");
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.CanMinimize;
        Width = 1000 + 2 * M; Height = 720 + 2 * M; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "Text");
        try { Icon = Imaging.CreateBitmapSourceFromHIcon(System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName).Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
        catch { }

        glass = Glass.Create(false);
        if (glass != null) new WindowInteropHelper(this).Owner = glass.Hwnd;

        var root = new Grid { Margin = new Thickness(M) };
        root.SetResourceReference(TextElement.ForegroundProperty, "Text");
        root.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        backdrop = new GlassBackdrop { Radius = R, MinTint = 0.45, BlurBehind = glass != null && Theme.Transparency, Look = () => ChromeLook };
        root.Children.Add(backdrop);
        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(cols);

        // sidebar
        var side = new DockPanel { Background = Brushes.Transparent };
        side.MouseLeftButtonDown += StartMove;
        var lights = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 18, 0, 0) };
        lights.Children.Add(Light("#FF5F57", "×", Loc.T("Close"), Close));
        lights.Children.Add(Light("#FEBC2E", "−", Loc.T("Minimize"), () => WindowState = WindowState.Minimized));
        DockPanel.SetDock(lights, System.Windows.Controls.Dock.Top);
        side.Children.Add(lights);
        var searchBox = SearchBox();
        DockPanel.SetDock(searchBox, System.Windows.Controls.Dock.Top);
        side.Children.Add(searchBox);
        side.Children.Add(new ScrollViewer { Content = nav, Margin = new Thickness(12, 4, 12, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        cols.Children.Add(side);

        // content
        var content = new Border { CornerRadius = new CornerRadius(0, R, R, 0) };
        content.SetResourceReference(Border.BackgroundProperty, "Content");
        Grid.SetColumn(content, 1);
        cols.Children.Add(content);
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        content.Child = body;
        var header = new Border { Background = Brushes.Transparent, Padding = new Thickness(28, 18, 28, 12), Child = pageTitle };
        header.MouseLeftButtonDown += StartMove;
        pageTitle.FontSize = 20; pageTitle.FontWeight = FontWeights.SemiBold;
        body.Children.Add(header);

        var preview = new DockPreview(S, true) { Height = 150 };
        previewCard = new Border { CornerRadius = new CornerRadius(14), Margin = new Thickness(28, 0, 28, 6), Child = preview, ClipToBounds = true };
        previewCard.Clip = new RectangleGeometry(new Rect(0, 0, 0, 0));
        previewCard.SizeChanged += (o, e) => previewCard.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        previewCard.ToolTip = Loc.T("Live preview — hover to magnify, drag icons to reorder, drag a divider up/down to resize icons, drag the ends of the dock to change its width.");
        Grid.SetRow(previewCard, 1);
        body.Children.Add(previewCard);

        scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 0, 20, 28), Content = host, Focusable = false };
        Grid.SetRow(scroller, 2);
        body.Children.Add(scroller);
        noResults.Text = Loc.T("No settings match your search."); noResults.Margin = new Thickness(4, 30, 0, 0); noResults.Visibility = Visibility.Collapsed;
        noResults.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        host.Children.Add(noResults);
        Content = root;

        BuildGeneral(); BuildStart(); BuildLayout(); BuildItems(); BuildAppearance(); BuildAnimations(); BuildBehavior(); BuildControlCenter();
#if MANAGED_TRAY
        BuildSystemTray();
#endif
        BuildDisplays(); BuildPresets();
        ShowPage("General");

        Action onChanged = () => { RefreshAll(); backdrop.BlurBehind = glass != null && Theme.Transparency; backdrop.InvalidateVisual(); };
        App.SettingsChanged += onChanged;
        Closed += delegate { App.SettingsChanged -= onChanged; if (glass != null) glass.Dispose(); };
        SourceInitialized += delegate { hwnd = new WindowInteropHelper(this).Handle; N.AddExStyle(hwnd, N.WS_EX_APPWINDOW); SyncGlass(); };
        LocationChanged += delegate { SyncGlass(); };
        SizeChanged += delegate { SyncGlass(); };
        StateChanged += delegate { SyncGlass(); };
        MouseMove += (o, e) => { if (moving) MoveWindow(); };
        MouseLeftButtonUp += delegate { if (moving) { moving = false; ReleaseMouseCapture(); } };
        PreviewKeyDown += (o, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && search.Text != "") { search.Text = ""; e.Handled = true; }
        };
    }

    // ---------- window chrome ----------
    Button Light(string color, string glyph, string tip, Action click)
    {
        var b = new Button { Background = (Brush)new BrushConverter().ConvertFromString(color), Content = glyph, ToolTip = tip, Margin = new Thickness(0, 0, 8, 0) };
        b.SetResourceReference(StyleProperty, "Light");
        b.Click += delegate { click(); };
        return b;
    }

    FrameworkElement SearchBox()
    {
        var g = new Grid { Margin = new Thickness(14, 18, 14, 10) };
        search.Padding = new Thickness(26, 5, 8, 5);
        search.ToolTip = Loc.T("Search all settings (Ctrl+F)");
        var glyph = new TextBlock { Text = "", FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        var hint = new TextBlock { Text = Loc.T("Search"), Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, FontSize = 13 };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Text3");
        search.TextChanged += delegate { hint.Visibility = search.Text == "" ? Visibility.Visible : Visibility.Hidden; Filter(search.Text); };
        g.Children.Add(search); g.Children.Add(glyph); g.Children.Add(hint);
        return g;
    }

    void StartMove(object o, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || hwnd == IntPtr.Zero) return;
        N.GetCursorPos(out moveStart);
        N.GetWindowRect(hwnd, out moveOrigin);
        moving = true;
        CaptureMouse();
        e.Handled = true;
    }

    // Moves this window and its blur window in one step so the glass never lags behind.
    void MoveWindow()
    {
        N.POINT p;
        N.GetCursorPos(out p);
        int x = moveOrigin.Left + p.X - moveStart.X, y = moveOrigin.Top + p.Y - moveStart.Y;
        var d = N.BeginDeferWindowPos(2);
        if (glass != null) d = N.DeferWindowPos(d, glass.Hwnd, IntPtr.Zero, x, y, 0, 0, N.SWP_NOSIZE | N.SWP_NOZORDER | N.SWP_NOACTIVATE);
        d = N.DeferWindowPos(d, hwnd, IntPtr.Zero, x, y, 0, 0, N.SWP_NOSIZE | N.SWP_NOZORDER | N.SWP_NOACTIVATE);
        N.EndDeferWindowPos(d);
    }

    void SyncGlass()
    {
        if (glass == null || hwnd == IntPtr.Zero) return;
        N.RECT r;
        N.GetWindowRect(hwnd, out r);
        bool visible = IsVisible && WindowState != WindowState.Minimized;
        glass.Place(r, visible);
        glass.Update(new Rect(M, M, ActualWidth - 2 * M, ActualHeight - 2 * M), R, VisualTreeHelper.GetDpi(this).DpiScaleX, 1, visible && Theme.Transparency);
    }

    // ---------- pages ----------
    Page AddPage(string name, string glyph, uint color, bool preview)
    {
        var p = new Page { Name = name, Glyph = glyph, Color = Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color), Preview = preview, Body = new StackPanel { Margin = new Thickness(0, 0, 0, 10) } };
        p.Heading = new TextBlock { Text = Loc.T(name), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 16, 0, 0), Visibility = Visibility.Collapsed };
        p.Body.Children.Add(p.Heading);
        var tile = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Background = new LinearGradientBrush(Lighten(p.Color), p.Color, 90) };
        var g = new TextBlock { Text = glyph, Foreground = Brushes.White, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        tile.Child = g;
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(tile);
        label.Children.Add(new TextBlock { Text = Loc.T(name), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        p.Nav = new RadioButton { Content = label, GroupName = "nav" };
        p.Nav.SetResourceReference(StyleProperty, "Nav");
        p.Nav.Checked += delegate { if (!syncing) { search.Text = ""; ShowPage(name); } };
        nav.Children.Add(p.Nav);
        host.Children.Add(p.Body);
        pages.Add(p);
        return p;
    }

    static Color Lighten(Color c) { return Color.FromRgb((byte)(c.R + (255 - c.R) * 0.25), (byte)(c.G + (255 - c.G) * 0.25), (byte)(c.B + (255 - c.B) * 0.25)); }

    public void ShowPage(string name)
    {
        var p = pages.FirstOrDefault(x => x.Name == name) ?? pages[0];
        current = p;
        syncing = true; p.Nav.IsChecked = true; syncing = false;
        if (search.Text != "") { search.Text = ""; return; } // Filter("") lays the page out
        Filter("");
        scroller.ScrollToTop();
    }

    void Filter(string q)
    {
        q = q.Trim().ToLowerInvariant();
        bool searching = q != "";
        bool anyAtAll = false;
        foreach (var p in pages)
        {
            bool pageMatch = searching && (Loc.T(p.Name).ToLowerInvariant().Contains(q) || p.Name.ToLowerInvariant().Contains(q)), any = false;
            foreach (var c in p.Cards)
            {
                bool cardAny = false, first = true;
                foreach (var r in c.Rows)
                {
                    bool show = !searching || pageMatch || r.Text.Contains(q);
                    r.El.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (r.Sep != null) r.Sep.Visibility = show && !first ? Visibility.Visible : Visibility.Collapsed;
                    if (show) { first = false; cardAny = true; }
                }
                if (c.Rows.Count == 0) cardAny = !searching || pageMatch;
                c.Box.Visibility = cardAny ? Visibility.Visible : Visibility.Collapsed;
                if (c.Header != null) c.Header.Visibility = c.Box.Visibility;
                any |= cardAny;
            }
            p.Body.Visibility = (searching ? any : p == current) ? Visibility.Visible : Visibility.Collapsed;
            p.Heading.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
            anyAtAll |= any;
        }
        noResults.Visibility = searching && !anyAtAll ? Visibility.Visible : Visibility.Collapsed;
        pageTitle.Text = searching ? Loc.T("Search results") : Loc.T(current.Name);
        previewCard.Visibility = !searching && current.Preview ? Visibility.Visible : Visibility.Collapsed;
        syncing = true;
        foreach (var p in pages) p.Nav.IsChecked = !searching && p == current;
        syncing = false;
    }

    void RefreshAll()
    {
        syncing = true;
        try { foreach (var r in refresh) r(); }
        finally { syncing = false; }
    }

    // ---------- row builders ----------
    Card AddCard(Page p, string header)
    {
        var c = new Card { Stack = new StackPanel() };
        if (header != null)
        {
            c.Header = new TextBlock { Text = header, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 18, 0, 8) };
            p.Body.Children.Add(c.Header);
        }
        else p.Body.Children.Add(new Border { Height = 14 });
        c.Box = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = c.Stack };
        c.Box.SetResourceReference(Border.BackgroundProperty, "Card");
        c.Box.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
        p.Body.Children.Add(c.Box);
        p.Cards.Add(c);
        return c;
    }

    void Add(Card c, FrameworkElement el, string text)
    {
        Border sep = null;
        if (c.Stack.Children.Count > 0)
        {
            sep = new Border { Height = 1, Margin = new Thickness(14, 0, 14, 0) };
            sep.SetResourceReference(Border.BackgroundProperty, "Sep");
            c.Stack.Children.Add(sep);
        }
        c.Stack.Children.Add(el);
        c.Rows.Add(new RowInfo { El = el, Sep = sep, Text = (text ?? "").ToLowerInvariant() });
    }

    static TextBlock Sub(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 16, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        return t;
    }

    FrameworkElement Row(Card c, string label, string tip, FrameworkElement control, string sub = null)
    {
        var g = new Grid { MinHeight = 46, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 8, 8, 8) };
        left.Children.Add(new TextBlock { Text = label, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        if (sub != null) left.Children.Add(Sub(sub));
        g.Children.Add(left);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(8, 6, 16, 6);
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
        }
        if (tip != null) g.ToolTip = tip;
        Add(c, g, label + " " + tip + " " + sub);
        return g;
    }

    void Note(Card c, string text)
    {
        var t = Sub(text);
        t.Margin = new Thickness(16, 10, 16, 10);
        Add(c, t, text);
    }

    ToggleButton Toggle(Card c, string label, string tip, Func<bool> get, Action<bool> set, string sub = null)
    {
        var t = new ToggleButton { IsChecked = get() };
        t.SetResourceReference(StyleProperty, "Switch");
        RoutedEventHandler h = delegate
        {
            if (syncing) return;
            try { set(t.IsChecked == true); App.Changed(); }
            catch (Exception e) { MessageBox.Show(e.Message, "Liquid Dock"); syncing = true; t.IsChecked = get(); syncing = false; }
        };
        t.Checked += h; t.Unchecked += h;
        refresh.Add(() => t.IsChecked = get());
        Row(c, label, tip, t, sub);
        return t;
    }

    ToggleButton Field(Card c, string field, string label, string tip, string sub = null)
    {
        var f = typeof(Settings).GetField(field);
        return Toggle(c, label, tip, () => (bool)f.GetValue(S), v => f.SetValue(S, v), sub);
    }

    static string Num(double v) { return Math.Round(v, 2).ToString(Loc.Culture); }

    FrameworkElement Slider(Card c, string label, string tip, double min, double max, double step, string unit, Func<double> get, Action<double> set, string sub = null)
    {
        var sl = new Slider { Minimum = min, Maximum = max, Width = 220, SmallChange = step, LargeChange = step * 10, TickFrequency = step, IsSnapToTickEnabled = true, Value = get() };
        var box = new TextBox { Width = 58, TextAlignment = TextAlignment.Right, Margin = new Thickness(12, 0, 6, 0), Text = Num(get()) };
        var u = new TextBlock { Text = unit, Width = 40, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        u.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        sl.ValueChanged += delegate
        {
            if (syncing) return;
            set(sl.Value);
            box.Text = Num(get());
            App.Changed();
        };
        Action commit = () =>
        {
            double v;
            if (double.TryParse(box.Text, NumberStyles.Float, Loc.Culture, out v) || double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                set(Math.Max(min, Math.Min(max, v)));
                App.Changed();
            }
            box.Text = Num(get());
            syncing = true; sl.Value = get(); syncing = false;
        };
        box.KeyDown += (o, e) => { if (e.Key == Key.Enter) commit(); };
        box.LostKeyboardFocus += delegate { commit(); };
        refresh.Add(() => { double v = get(); if (sl.Value != v) sl.Value = v; if (!box.IsKeyboardFocused) box.Text = Num(v); });
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(sl); panel.Children.Add(box); panel.Children.Add(u);
        return Row(c, label, tip, panel, sub);
    }

    FrameworkElement Slider(Card c, string field, string label, string unit, string tip, double step = 1, string sub = null)
    {
        double[] r = Settings.Ranges[field];
        return Slider(c, label, tip, r[0], r[1], step, unit, () => S.Get(field), v => S.Set(field, v), sub);
    }

    FrameworkElement Segments<T>(Card c, string label, string tip, Func<T> get, Action<T> set, params object[] options)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var frame = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = bar };
        frame.SetResourceReference(Border.BackgroundProperty, "Field");
        string group = "seg" + Guid.NewGuid().ToString("N");
        var names = new List<string>();
        for (int i = 0; i + 1 < options.Length; i += 2)
        {
            T val = (T)options[i];
            names.Add((string)options[i + 1]);
            var rb = new RadioButton { Content = options[i + 1], GroupName = group, IsChecked = Equals(get(), val) };
            rb.SetResourceReference(StyleProperty, "Segment");
            rb.Checked += delegate { if (!syncing) { set(val); App.Changed(); } };
            refresh.Add(() => rb.IsChecked = Equals(get(), val));
            bar.Children.Add(rb);
        }
        return Row(c, label, tip + " " + string.Join(" ", names), frame);
    }

    Button Btn(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0) };
        if (accent) b.SetResourceReference(StyleProperty, "AccentButton");
        b.Click += delegate
        {
            try { click(); }
            catch (Exception e) { MessageBox.Show(e.Message, "Liquid Dock", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        return b;
    }

    static StackPanel Hor(params UIElement[] els)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in els) p.Children.Add(e);
        return p;
    }

    bool Confirm(string text) { return MessageBox.Show(this, text, "Liquid Dock", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK; }

    void BuildStart()
    {
        var p = AddPage("Start menu", "", 0x0A84FF, false);
        var c = AddCard(p, Loc.T("Access"));
        Toggle(c, Loc.T("Show Start in the dock"), Loc.T("Adds a Start button to Liquid Dock without changing the Windows key."),
            () => S.Items.Any(i => i.Kind == ItemKind.Launcher),
            v => { if (v && !S.Items.Any(i => i.Kind == ItemKind.Launcher)) S.Items.Insert(0, new ItemSpec { Kind = ItemKind.Launcher });
                   else if (!v) S.Items.RemoveAll(i => i.Kind == ItemKind.Launcher); });
        Field(c, "StartOnWinTap", Loc.T("Replace Windows Start on Win tap"),
            Loc.T("Win alone opens Liquid Dock; Windows shortcuts keep working. Ctrl+Esc opens the standard Start menu."));
        HotkeyRow(c, "LauncherHotkey", Loc.T("Open Start"), Loc.T("Additional shortcut for Liquid Dock Start."));
        var shortcut = Sub(""); shortcut.Margin = new Thickness(16, 0, 16, 10);
        refresh.Add(() => { shortcut.Text = App.Dock == null ? "" : App.Dock.HotkeyStatus;
            if (App.Dock != null && S.StartOnWinTap && !App.WinStartActive)
                shortcut.Text = Loc.T("Replacement is unavailable. Windows Start remains active.");
            shortcut.Visibility = shortcut.Text == "" ? Visibility.Collapsed : Visibility.Visible; });
        c.Stack.Children.Add(shortcut);
        c = AddCard(p, Loc.T("Start layout"));
        Slider(c, "StartWidth", Loc.T("Start width"), "px", Loc.T("Maximum width; shrinks to fit the monitor."), 10);
        Slider(c, "StartHeight", Loc.T("Start height"), "px", Loc.T("Maximum height; shrinks to stay beside the dock."), 10);
        Slider(c, "StartOpacity", Loc.T("Start glass opacity"), "%", Loc.T("Changes the Start background only, not text or icons."));
        Slider(c, "StartDockGap", Loc.T("Gap between Start and dock"), "px", Loc.T("Space between the visible edges of the menu and the dock."));
        Slider(c, "StartCategoryGap", Loc.T("Category spacing"), "px", Loc.T("Horizontal and vertical spacing between category cards."));
        Note(c, Loc.T("Start follows the dock theme, glass tint and reflections."));
        Row(c, Loc.T("Preview Start"), Loc.T("Open Start to see the current size and appearance."), Btn(Loc.T("Open"), App.ShowLauncher));

        c = AddCard(p, Loc.T("Start sections"));
        Field(c, "StartShowPinned", Loc.T("Show pinned apps"), Loc.T("Hiding this section does not remove your pins."));
        Field(c, "StartShowRecent", Loc.T("Show recent items"), Loc.T("Show recent apps and files on the Start home screen."));
        Field(c, "StartShowCategories", Loc.T("Show categories"), Loc.T("You can still open All apps and search without categories."));

        c = AddCard(p, Loc.T("Animations"));
        var animate = Field(c, "StartMotion", Loc.T("Animate Start"), Loc.T("Uses the dock animation speed. Respects Windows and dock animation settings."));
        var categoryAnimation = Field(c, "StartCategoryMotion", Loc.T("Animate category cards"), Loc.T("Expand categories from their card and shrink them back when closed."));
        var closeAnimation = Field(c, "StartCloseMotion", Loc.T("Animate closing Start"), Loc.T("Fade the menu toward the dock instead of closing instantly."));
        refresh.Add(() => { categoryAnimation.IsEnabled = closeAnimation.IsEnabled = animate.IsChecked == true && S.Animations; });

        c = AddCard(p, Loc.T("Search and behavior"));
        Field(c, "StartSearchSettings", Loc.T("Find Windows settings"), Loc.T("Include system Settings shortcuts in search results."));
        Field(c, "StartSearchDocuments", Loc.T("Find recent documents"), Loc.T("Include local recent files in search results."));
        Field(c, "StartCloseOutside", Loc.T("Close Start when it loses focus"), Loc.T("Closes when you click outside or switch to another window."));
        Row(c, Loc.T("Windows settings"), Loc.T("Opens the system Settings app."), Btn(Loc.T("Open"), () => Shell.Launch("ms-settings:")));
    }

    // ---------- General ----------
    void BuildGeneral()
    {
        var p = AddPage("General", "", 0x8E8E93, false);
        var language = AddCard(p, Loc.T("Language"));
        Segments(language, Loc.T("Interface language"), Loc.T("Changes the language of menus, settings and built-in widgets."),
            () => S.UiLanguage, App.SetLanguage, "en", "English", "ru", "Русский");
        var c = AddCard(p, Loc.T("Startup & visibility"));
        Toggle(c, Loc.T("Launch at Windows startup"), Loc.T("Starts Liquid Dock when you sign in to Windows."), () => Startup.Enabled, v => Startup.Enabled = v);
        Field(c, "TrayIcon", Loc.T("Show icon in the system tray"), Loc.T("A tray icon gives quick access to Settings, hiding the dock, and quitting. Without it, run LiquidDock.exe again to open Settings."));
        Toggle(c, Loc.T("Show the dock"), Loc.T("Hides the dock completely until you show it again here, with the shortcut, or from the tray."),
            () => App.Dock == null || !App.Dock.UserHidden, v => App.Dock.SetHidden(!v));

        c = AddCard(p, Loc.T("Keyboard shortcuts"));
        HotkeyRow(c, "ToggleHotkey", Loc.T("Show or hide the dock"), Loc.T("Works from any app."));
        HotkeyRow(c, "SettingsHotkey", Loc.T("Open Liquid Dock Settings"), Loc.T("Works from any app."));

        var status = Sub("");
        status.Margin = new Thickness(16, 0, 16, 10);
        refresh.Add(() => { status.Text = App.Dock == null ? "" : App.Dock.HotkeyStatus; status.Visibility = status.Text == "" ? Visibility.Collapsed : Visibility.Visible; });
        c.Stack.Children.Add(status);
        Note(c, Loc.T("Click a shortcut box and press the keys you want (at least one of Ctrl, Alt, Shift or Win). Backspace removes the shortcut."));

        c = AddCard(p, Loc.T("Your data"));
        Row(c, Loc.T("Settings save automatically"), Loc.T("Every change is written to settings.json a moment after you make it."), Btn(Loc.T("Open Folder"), () => { Directory.CreateDirectory(Store.Dir); Process.Start(Store.Dir); }),
            Loc.T("Stored in ") + Store.Dir);
        Row(c, Loc.T("Reset look and behavior"), Loc.T("Restores every setting except your dock items, displays and shortcuts."), Btn(Loc.T("Reset…"), () =>
        {
            if (!Confirm(Loc.T("Reset appearance, layout, animation and behavior settings to their defaults? Your dock items are kept."))) return;
            S.ApplyPreset(new Settings());
            App.Changed();
        }));

        c = AddCard(p, Loc.T("About"));
        Row(c, "Liquid Dock 2.1", null, Btn(Loc.T("Quit Liquid Dock"), App.Quit),
            Loc.T("A Liquid Glass dock for Windows 10 and 11. This build is a standalone .exe with no online update service: to update, replace LiquidDock.exe with a newer copy."));
    }

    void HotkeyRow(Card c, string field, string label, string tip)
    {
        var f = typeof(Settings).GetField(field);
        var box = new TextBox { Width = 170, IsReadOnly = true, IsReadOnlyCaretVisible = false, TextAlignment = TextAlignment.Center, Cursor = Cursors.Hand };
        Func<string> show = () => { string v = (string)f.GetValue(S); return v == "" ? Loc.T("None") : v; };
        box.Text = show();
        box.GotKeyboardFocus += delegate { box.Text = Loc.T("Type a shortcut…"); };
        box.LostKeyboardFocus += delegate { box.Text = show(); };
        box.PreviewKeyDown += (o, e) =>
        {
            e.Handled = true;
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (k == Key.Escape || k == Key.Tab) { Keyboard.ClearFocus(); return; }
            if (k == Key.Back || k == Key.Delete) { f.SetValue(S, ""); App.Changed(); Keyboard.ClearFocus(); return; }
            if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin) return;
            if (Keyboard.Modifiers == ModifierKeys.None) { box.Text = Loc.T("Add Ctrl, Alt, Shift or Win"); return; }
            f.SetValue(S, Hotkey.Format(Keyboard.Modifiers, k));
            App.Changed();
            Keyboard.ClearFocus();
        };
        refresh.Add(() => { if (!box.IsKeyboardFocused) box.Text = show(); });
        Row(c, label, tip, box);
    }

    // ---------- Layout ----------
    void BuildLayout()
    {
        var p = AddPage("Layout", "", 0x0A84FF, true);
        var c = AddCard(p, Loc.T("Size"));
        Slider(c, "IconSize", Loc.T("Icon size"), Loc.T("px"), Loc.T("Size of each icon at rest, before magnification and overall scale."));
        Slider(c, "Scale", Loc.T("Overall scale"), "%", Loc.T("Scales the whole dock: icons, padding, spacing and corners."));
        Note(c, Loc.T("Tip: drag a divider in the dock up or down to resize icons, or drag either end of the dock to set its width — in the preview above or on the real dock."));
        c = AddCard(p, Loc.T("Shape"));
        Slider(c, "MinLength", Loc.T("Minimum width"), Loc.T("px"), Loc.T("The dock is at least this long; 0 fits it to the icons."));
        var height = Slider(c, "PaddingY", Loc.T("Vertical padding"), Loc.T("px"), Loc.T("Space above and below the icons. This sets the dock's height."));
        var heightNote = Sub("");
        ((StackPanel)((Grid)height).Children[0]).Children.Add(heightNote);
        refresh.Add(() => heightNote.Text = Loc.T("Dock height: ") + Math.Round((S.IconSize + 2 * S.PaddingY) * S.Scale / 100) + Loc.T(" px"));
        Slider(c, "PaddingX", Loc.T("Side padding"), Loc.T("px"), Loc.T("Space between the dock's ends and the first and last icons."));
        Slider(c, "Spacing", Loc.T("Icon spacing"), Loc.T("px"), Loc.T("Gap between neighbouring icons."));
        Slider(c, "CornerRadius", Loc.T("Corner radius"), Loc.T("px"), Loc.T("How rounded the glass is. Large values make a pill."));
        Slider(c, "EdgeOffset", Loc.T("Distance from screen edge"), Loc.T("px"), Loc.T("Gap between the dock and the edge of the screen (or the taskbar)."));
        RefreshAll();
    }

    // ---------- Items ----------
    void BuildItems()
    {
        var p = AddPage("Items", "", 0xFF9F0A, true);
        var c = AddCard(p, Loc.T("Dock items"));
        var editor = new ItemsEditor(this);
        Add(c, editor, Loc.T("items apps pin unpin reorder add application divider folder group widget clock battery music now playing remove rename"));
        refresh.Add(editor.Refresh);
        Note(c, Loc.T("Drag rows to reorder, or drag icons directly in the dock. Drop an app onto a folder to group it. Drag files or shortcuts from File Explorer onto the dock or this list to pin them."));
        c = AddCard(p, Loc.T("Running apps"));
        Field(c, "Indicators", Loc.T("Show running indicators"), Loc.T("A dot under each app that has open windows."));
        Field(c, "WindowDots", Loc.T("One dot per window"), Loc.T("Shows up to three dots when an app has several windows open."));
        Row(c, Loc.T("Reset dock items"), Loc.T("Replaces your items with the default set."), Btn(Loc.T("Reset Items…"), () =>
        {
            if (!Confirm(Loc.T("Replace all dock items with the defaults?"))) return;
            S.Items = Settings.DefaultItems();
            App.Changed();
        }));
    }

    // ---------- Appearance ----------
    void BuildAppearance()
    {
        var p = AddPage("Appearance", "", 0x5E5CE6, true);
        var c = AddCard(p, null);
        Segments(c, Loc.T("Appearance"), Loc.T("Follow Windows, or force light or dark glass."), () => S.Theme, v => S.Theme = v,
            ThemeMode.Auto, Loc.T("Auto"), ThemeMode.Light, Loc.T("Light"), ThemeMode.Dark, Loc.T("Dark"));

        c = AddCard(p, Loc.T("Liquid Glass"));
        var styles = new StackPanel { Orientation = Orientation.Horizontal };
        styles.Children.Add(StyleCard("Clear", 12, 100));
        styles.Children.Add(StyleCard("Tinted", 50, 100));
        Row(c, Loc.T("Glass style"), Loc.T("Clear lets the desktop show through; Tinted is frostier and easier to read over busy wallpapers."), styles, Loc.T("Choose your preferred look for Liquid Glass."));
        Swatches(c);
        Slider(c, "TintOpacity", Loc.T("Tint strength"), "%", Loc.T("How strongly the tint colour covers the glass. Lower = more transparent."));
        Slider(c, "Blur", Loc.T("Background blur"), "%", Loc.T("Blends from clear glass (0) to fully blurred backdrop (100)."));
        Slider(c, "Reflection", Loc.T("Reflections"), "%", Loc.T("Specular sheen and the bright refraction band along the glass edge."));
        Slider(c, "Border", Loc.T("Border brightness"), "%", Loc.T("The thin rim of light around the glass."));
        Slider(c, "Shadow", Loc.T("Shadow"), "%", Loc.T("Soft shadow under the dock."));
        if (!Glass.Supported) Note(c, Loc.T("Live background blur needs Windows 11. On this PC the glass uses a frosted tint instead."));

        c = AddCard(p, Loc.T("Labels"));
        Field(c, "Labels", Loc.T("Show names on hover"), Loc.T("A small glass label with the app name (or widget info) above the icon under the cursor."));
    }

    FrameworkElement StyleCard(string name, double tint, double blur)
    {
        var pic = new Grid { Width = 112, Height = 70 };
        pic.Children.Add(new Border { CornerRadius = new CornerRadius(9), Background = new LinearGradientBrush(Color.FromRgb(0x2A, 0x5B, 0xD7), Color.FromRgb(0x8E, 0xC5, 0xE8), 35) });
        pic.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12), Margin = new Thickness(14, 22, 14, 22), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)),
            Background = new SolidColorBrush(Color.FromArgb((byte)(tint * 2.55 + 25), 0xF0, 0xF4, 0xFF))
        });
        var content = new StackPanel();
        content.Children.Add(pic);
        content.Children.Add(new TextBlock { Text = Loc.T(name), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 1) });
        var rb = new RadioButton { Content = content, GroupName = "glassStyle", Margin = new Thickness(6, 0, 0, 0) };
        rb.SetResourceReference(StyleProperty, "PictureCard");
        Func<bool> isThis = () => name == "Clear" ? S.TintOpacity < 30 : S.TintOpacity >= 30;
        rb.IsChecked = isThis();
        rb.Checked += delegate { if (syncing) return; S.TintOpacity = tint; S.Blur = blur; App.Changed(); };
        refresh.Add(() => rb.IsChecked = isThis());
        return rb;
    }

    void Swatches(Card c)
    {
        var colors = new[] { "", "#0A84FF", "#BF5AF2", "#FF375F", "#FF453A", "#FF9F0A", "#FFD60A", "#30D158", "#8E8E93", "#1C1C1E" };
        var names = new[] { Loc.T("Automatic"), Loc.T("Blue"), Loc.T("Purple"), Loc.T("Pink"), Loc.T("Red"), Loc.T("Orange"), Loc.T("Yellow"), Loc.T("Green"), Loc.T("Graphite"), Loc.T("Black") };
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < colors.Length; i++)
        {
            string hex = colors[i];
            var rb = new RadioButton { GroupName = "tint", ToolTip = names[i], IsChecked = S.Tint == hex };
            rb.Background = hex == "" ? (Brush)new LinearGradientBrush(Colors.White, Color.FromRgb(0x2C, 0x2C, 0x2E), 45) : new SolidColorBrush(Settings.ParseColor(hex).Value);
            rb.SetResourceReference(StyleProperty, "Swatch");
            rb.Checked += delegate { if (!syncing) { S.Tint = hex; App.Changed(); } };
            refresh.Add(() => rb.IsChecked = S.Tint == hex);
            bar.Children.Add(rb);
        }
        var custom = new RadioButton { GroupName = "tint", ToolTip = Loc.T("Custom colour…") };
        custom.Background = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Colors.Red, 0), new GradientStop(Colors.Yellow, 0.33), new GradientStop(Colors.Cyan, 0.66), new GradientStop(Colors.Magenta, 1) }, 45);
        custom.SetResourceReference(StyleProperty, "Swatch");
        custom.PreviewMouseLeftButtonUp += (o, e) =>
        {
            e.Handled = true;
            using (var dlg = new Forms.ColorDialog { FullOpen = true })
            {
                var cur = GlassLook.TintColor(S, Theme.Light);
                dlg.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
                if (dlg.ShowDialog() != Forms.DialogResult.OK) return;
                S.Tint = "#" + dlg.Color.R.ToString("X2") + dlg.Color.G.ToString("X2") + dlg.Color.B.ToString("X2");
                App.Changed();
            }
        };
        refresh.Add(() => custom.IsChecked = !colors.Contains(S.Tint));
        bar.Children.Add(custom);
        Row(c, Loc.T("Tint colour"), Loc.T("Colour mixed into the glass. Automatic is white in light mode and graphite in dark mode."), bar);
    }

    // ---------- Animations ----------
    void BuildAnimations()
    {
        var p = AddPage("Animations", "", 0xBF5AF2, true);
        var c = AddCard(p, Loc.T("Motion"));
        Field(c, "Animations", Loc.T("Enable animations"), Loc.T("Turn off for instant, motion-free changes everywhere."));
        var deps = new List<FrameworkElement>();
        deps.Add(Segments(c, Loc.T("Motion style"), Loc.T("Smooth eases into place; Spring adds a natural, slightly bouncy settle."), () => S.Motion, v => S.Motion = v,
            MotionKind.Smooth, Loc.T("Smooth"), MotionKind.Spring, Loc.T("Spring")));
        var spring = Slider(c, "Springiness", Loc.T("Springiness"), "%", Loc.T("How much spring motion overshoots before it settles."));
        deps.Add(spring);
        deps.Add(Slider(c, "Speed", Loc.T("Animation speed"), "%", Loc.T("Speeds up or slows down every animation.")));
        deps.Add(Segments(c, Loc.T("Hide and show transition"), Loc.T("How the dock leaves and returns when it auto-hides."), () => S.HideStyle, v => S.HideStyle = v,
            HideStyle.Slide, Loc.T("Slide"), HideStyle.Fade, Loc.T("Fade"), HideStyle.SlideFade, Loc.T("Slide + Fade")));
        deps.Add(Field(c, "Bounce", Loc.T("Bounce when opening apps"), Loc.T("Icons hop while an app starts.")));

        c = AddCard(p, Loc.T("Hover"));
        Field(c, "Magnify", Loc.T("Magnification"), Loc.T("Icons near the cursor grow in a smooth wave."));
        var mag = Slider(c, "Magnification", Loc.T("Magnification amount"), "%", Loc.T("Size of the icon right under the cursor."), 1);
        var wave = Slider(c, "WaveWidth", Loc.T("Wave width"), Loc.T("icons"), Loc.T("How many neighbouring icons grow with it, on each side."), 0.1);
        Slider(c, "Lift", Loc.T("Hover lift"), Loc.T("px"), Loc.T("Raises the icon under the cursor."));
        refresh.Add(() =>
        {
            foreach (var d in deps) d.IsEnabled = S.Animations;
            spring.IsEnabled = S.Animations && S.Motion == MotionKind.Spring;
            mag.IsEnabled = wave.IsEnabled = S.Magnify;
        });
        RefreshAll();
    }

    // ---------- Behavior ----------
    void BuildBehavior()
    {
        var p = AddPage("Behavior", "", 0x30D158, false);
        var c = AddCard(p, Loc.T("Position"));
        Segments(c, Loc.T("Position on screen"), Loc.T("Which screen edge the dock sits on. Remembered per display."), () => Pos().Edge, v => Pos().Edge = v,
            Edge.Left, Loc.T("Left"), Edge.Bottom, Loc.T("Bottom"), Edge.Right, Loc.T("Right"), Edge.Top, Loc.T("Top"));
        Segments(c, Loc.T("Alignment"), Loc.T("Where along that edge the dock sits."), () => Pos().Align, v => Pos().Align = v,
            Align.Start, Loc.T("Start"), Align.Center, Loc.T("Center"), Align.End, Loc.T("End"));

        c = AddCard(p, Loc.T("Showing and hiding"));
        Field(c, "AutoHide", Loc.T("Automatically hide and show the dock"), Loc.T("The dock slides away when not in use and returns when the cursor touches its screen edge."));
        Slider(c, "RevealDelay", Loc.T("Reveal delay"), Loc.T("ms"), Loc.T("How long the cursor must rest at the edge before the dock appears."), 10);
        Slider(c, "HideDelay", Loc.T("Hide delay"), Loc.T("ms"), Loc.T("How long after the cursor leaves before the dock hides."), 10);
        Field(c, "AlwaysOnTop", Loc.T("Keep the dock above other windows"), Loc.T("Off: windows can cover the dock."));
        Segments(c, Loc.T("With maximized windows"), Loc.T("Stay visible: the dock floats over windows. Hide: it tucks away whenever a window overlaps it. Reserve space: maximized windows stop above the dock, like the taskbar."),
            () => S.Maximized, v => S.Maximized = v, MaximizedMode.Overlap, Loc.T("Stay visible"), MaximizedMode.Hide, Loc.T("Hide"), MaximizedMode.Reserve, Loc.T("Reserve space"));

        Field(c, "HideTaskbar", Loc.T("Hide the Windows taskbar"), Loc.T("Hides the taskbar on every display while the dock is running and showing. Its original state comes back when you turn this off, hide the dock, or quit."));

        c = AddCard(p, Loc.T("Gaming mode"));
        Field(c, "HideInFullscreen", Loc.T("Hide during fullscreen apps and games"), Loc.T("The dock disappears, stops scanning windows and pauses widgets while a fullscreen app or game is in front, so it can't be clicked by accident or cost frames."));
    }

    DisplayPos Pos() { return S.Pos(Monitors.Find(S.Monitor).Id); }

#if MANAGED_TRAY
    void BuildSystemTray()
    {
        var p = AddPage("System tray", "⋯", 0x5E5CE6, false);
        var c = AddCard(p, Loc.T("Tray icon grid"));
        Field(c, "TrayInheritLayout", Loc.T("Follow dock sizing"), Loc.T("Uses proportional dock icon size, scale, spacing and padding."));
        Slider(c, "TrayPanelColumns", Loc.T("Icons per row"), "", Loc.T("Number of columns in the tray panel."));
        var layout = new[] {
            Slider(c, "TrayPanelIconSize", Loc.T("Icon size"), Loc.T("px"), Loc.T("Size of tray icon artwork.")),
            Slider(c, "TrayPanelSpacing", Loc.T("Icon spacing"), Loc.T("px"), Loc.T("Space between tray icons.")),
            Slider(c, "TrayPanelPadding", Loc.T("Panel padding"), Loc.T("px"), Loc.T("Space around the tray grid.")),
            Slider(c, "TrayPanelScale", Loc.T("Size"), "%", Loc.T("Scale of the entire tray panel."))
        };
        c = AddCard(p, Loc.T("Appearance"));
        Field(c, "TrayInheritGlass", Loc.T("Follow dock glass"), Loc.T("Uses dock tint, opacity, blur and corner radius."));
        var appearance = new[] {
            Slider(c, "TrayPanelOpacity", Loc.T("Glass opacity"), "%", Loc.T("Changes the tray background only, not the icons.")),
            Slider(c, "TrayPanelBlur", Loc.T("Background blur"), "%", Loc.T("Blends from clear glass (0) to fully blurred backdrop (100).")),
            Slider(c, "TrayPanelRadius", Loc.T("Corner radius"), Loc.T("px"), Loc.T("How rounded the panel's corners are."))
        };
        refresh.Add(() => { foreach(var e in layout) e.IsEnabled = !S.TrayInheritLayout; foreach(var e in appearance) e.IsEnabled = !S.TrayInheritGlass; });
        Note(c, Loc.T("The tray always follows the dock theme, tint color, reflections and animation. Reopen the tray to see changes."));
        Row(c, Loc.T("Reset tray appearance"), Loc.T("Restore the tray defaults without changing the dock or Control Center."),
            Btn(Loc.T("Reset"), () => {
                var d = new Settings();
                S.TrayInheritLayout = d.TrayInheritLayout; S.TrayInheritGlass = d.TrayInheritGlass;
                foreach (var k in Settings.Ranges.Keys.Where(k => k.StartsWith("TrayPanel"))) S.Set(k, d.Get(k));
                App.Changed();
            }));
        RefreshAll();
    }
#endif
    // ---------- Control Center ----------
    void BuildControlCenter()
    {
        var p = AddPage("Control Center", "", 0xFF375F, false);
        var c = AddCard(p, null);
        Toggle(c, Loc.T("Show Control Center in the dock"), Loc.T("Its icon opens the panel. Click outside the panel or press Esc to close it; Esc also steps back from a detail view."),
            () => S.Items.Any(i => i.Kind == ItemKind.ControlCenter),
            v => { if (v) S.Items.Add(new ItemSpec { Kind = ItemKind.ControlCenter }); else S.Items.RemoveAll(i => i.Kind == ItemKind.ControlCenter); });

        c = AddCard(p, Loc.T("Controls"));
        var list = new StackPanel();
        Add(c, list, Loc.T("controls order ") + string.Join(" ", ControlCenter.Modules.Select(m => m.Name + " " + m.Help)));
        var focusable = new Dictionary<string, Control>();
        string shown = null;
        Action fill = () =>
        {
            string sig = string.Join(",", S.CcControls) + "|" + string.Join(",", ControlCenter.Modules.Select(m => ControlCenter.Unavailable(m.Id)));
            if (sig == shown) return;
            shown = sig;
            var had = focusable.FirstOrDefault(kv => kv.Value.IsKeyboardFocused).Key; // rebuilding must not lose the keyboard user's place
            focusable.Clear();
            list.Children.Clear();
            foreach (var m in S.CcControls.Select(ControlCenter.Find).Concat(ControlCenter.Modules.Where(m => !S.CcControls.Contains(m.Id))))
                list.Children.Add(ControlRow(m, list.Children.Count > 0, focusable));
            Control again;
            if (had != null && focusable.TryGetValue(had, out again)) Dispatcher.BeginInvoke(new Action(() => again.Focus()), DispatcherPriority.Input);
        };
        Sys.Start(); Sys.PollAudio(); Widgets.ReadBattery();
        fill();
        refresh.Add(fill);
        Action onSys = () => fill(); // availability is known once radios and brightness have been read
        Sys.Changed += onSys;
        Closed += delegate { Sys.Changed -= onSys; };
        Note(c, Loc.T("Turn controls on or off and use the arrows to set their order. Wide controls take the first free space that fits, like on a Mac."));

        c = AddCard(p, Loc.T("Appearance"));
        Slider(c, "CcOpacity", Loc.T("Glass opacity"), "%", Loc.T("How frosted the panel is. Lower lets more of the desktop show through."));
        Slider(c, "CcRadius", Loc.T("Corner radius"), Loc.T("px"), Loc.T("How rounded the panel's corners are."));
        Slider(c, "CcScale", Loc.T("Size"), "%", Loc.T("Scales the whole panel and its controls."));
        Note(c, Loc.T("The panel also follows the Light / Dark appearance and the animation settings."));
    }

    FrameworkElement ControlRow(CcModule m, bool separator, Dictionary<string, Control> focusable)
    {
        int at = S.CcControls.IndexOf(m.Id);
        bool on = at >= 0;
        string why = ControlCenter.Unavailable(m.Id);
        var g = new Grid { MinHeight = 52 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        if (separator)
        {
            var sep = new Border { Height = 1, Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            sep.SetResourceReference(Border.BackgroundProperty, "Sep");
            Grid.SetColumnSpan(sep, 5);
            g.Children.Add(sep);
        }
        var tile = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(16, 0, 12, 0) };
        tile.SetResourceReference(Border.BackgroundProperty, on ? "Accent" : "Text3");
        var glyph = new TextBlock { Text = m.Glyph, FontSize = 13, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        tile.Child = glyph;
        g.Children.Add(tile);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 8, 8) };
        text.Children.Add(new TextBlock { Text = m.Name, FontSize = 13.5 });
        text.Children.Add(Sub(why == null ? m.Help : m.Help + Loc.T(" Not available on this PC: ") + why));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        Func<string, string, int, Button> arrow = (glyphText, tip, d) =>
        {
            var t = new TextBlock { Text = glyphText, FontSize = 12 };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            var b = new Button { Content = t, ToolTip = tip, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(b, tip + " " + m.Name);
            b.IsEnabled = on && at + d >= 0 && at + d < S.CcControls.Count;
            b.Click += delegate { S.CcControls.RemoveAt(at); S.CcControls.Insert(at + d, m.Id); App.Changed(); };
            focusable[m.Id + tip] = b;
            return b;
        };
        var up = arrow("", Loc.T("Move up"), -1);
        var down = arrow("", Loc.T("Move down"), 1);
        Grid.SetColumn(up, 2); Grid.SetColumn(down, 3);
        g.Children.Add(up); g.Children.Add(down);
        var sw = new ToggleButton { IsChecked = on, Margin = new Thickness(8, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        sw.SetResourceReference(StyleProperty, "Switch");
        AutomationProperties.SetName(sw, Loc.T("Show ") + m.Name);
        RoutedEventHandler h = delegate
        {
            S.CcControls.Remove(m.Id);
            if (sw.IsChecked == true) S.CcControls.Add(m.Id);
            App.Changed();
        };
        sw.Checked += h; sw.Unchecked += h;
        focusable[m.Id + "switch"] = sw;
        Grid.SetColumn(sw, 4);
        g.Children.Add(sw);
        return g;
    }

    // ---------- Displays ----------
    void BuildDisplays()
    {
        var p = AddPage("Displays", "", 0x40C8E0, false);
        var c = AddCard(p, Loc.T("Display"));
        var map = new Canvas { Height = 130, Margin = new Thickness(16, 14, 16, 4) };
        Add(c, map, Loc.T("display monitor screen map"));
        var pick = new Button { MinWidth = 260, HorizontalContentAlignment = HorizontalAlignment.Left };
        pick.Click += delegate
        {
            var m = new ContextMenu { PlacementTarget = pick, Placement = PlacementMode.Bottom };
            foreach (var mon in Monitors.All())
            {
                var id = mon.Id;
                var mi = new MenuItem { Header = mon.Label, IsChecked = Monitors.Find(S.Monitor).Id == id };
                mi.Click += delegate { S.Monitor = id; App.Changed(); };
                m.Items.Add(mi);
            }
            m.IsOpen = true;
        };
        Row(c, Loc.T("Show the dock on"), Loc.T("Pick a display. If it's unplugged, the dock moves to the primary display until it returns."), pick);
        Action drawMap = () =>
        {
            pick.Content = Monitors.Find(S.Monitor).Label + "  ▾";
            map.Children.Clear();
            var all = Monitors.All();
            if (all.Count == 0 || map.ActualWidth < 10) return;
            int l = all.Min(m => m.Bounds.Left), t = all.Min(m => m.Bounds.Top), r = all.Max(m => m.Bounds.Right), b = all.Max(m => m.Bounds.Bottom);
            double k = Math.Min(map.ActualWidth / (r - l), map.Height / (b - t));
            double ox = (map.ActualWidth - (r - l) * k) / 2;
            string sel = Monitors.Find(S.Monitor).Id;
            for (int i = 0; i < all.Count; i++)
            {
                var m = all[i];
                string id = m.Id;
                var box = new Border
                {
                    Width = Math.Max(10, m.Bounds.Width * k - 6), Height = Math.Max(10, m.Bounds.Height * k - 6), CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(id == sel ? 3 : 1), Cursor = Cursors.Hand, ToolTip = m.Label,
                    Background = new LinearGradientBrush(Color.FromRgb(0x3F, 0x7F, 0xD9), Color.FromRgb(0x9C, 0xC6, 0xE6), 30),
                    Child = new TextBlock { Text = (i + 1).ToString(), Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                box.SetResourceReference(Border.BorderBrushProperty, id == sel ? "Accent" : "CardStroke");
                box.MouseLeftButtonUp += delegate { S.Monitor = id; App.Changed(); };
                Canvas.SetLeft(box, ox + (m.Bounds.Left - l) * k + 3);
                Canvas.SetTop(box, (m.Bounds.Top - t) * k + 3);
                map.Children.Add(box);
            }
        };
        map.SizeChanged += delegate { drawMap(); };
        refresh.Add(drawMap);
        drawMap();

        c = AddCard(p, Loc.T("Position on this display"));
        Segments(c, Loc.T("Screen edge"), Loc.T("Which edge of this display the dock sits on."), () => Pos().Edge, v => Pos().Edge = v,
            Edge.Left, Loc.T("Left"), Edge.Bottom, Loc.T("Bottom"), Edge.Right, Loc.T("Right"), Edge.Top, Loc.T("Top"));
        Segments(c, Loc.T("Alignment"), Loc.T("Where along the edge the dock sits."), () => Pos().Align, v => Pos().Align = v,
            Align.Start, Loc.T("Start"), Align.Center, Loc.T("Center"), Align.End, Loc.T("End"));
        Slider(c, Loc.T("Horizontal offset"), Loc.T("Moves the dock left (negative) or right (positive) on this display."), -1200, 1200, 1, Loc.T("px"), () => Pos().OffsetX, v => Pos().OffsetX = v);
        Slider(c, Loc.T("Vertical offset"), Loc.T("Moves the dock up (negative) or down (positive) on this display."), -1200, 1200, 1, Loc.T("px"), () => Pos().OffsetY, v => Pos().OffsetY = v);
        Row(c, Loc.T("Reset offsets"), Loc.T("Puts the dock back in its default spot on this display."), Btn(Loc.T("Reset"), () => { Pos().OffsetX = 0; Pos().OffsetY = 0; App.Changed(); }));
        Note(c, Loc.T("Edge, alignment and offsets are remembered separately for each display."));
    }

    // ---------- Presets ----------
    void BuildPresets()
    {
        var p = AddPage("Presets", "", 0xFF375F, false);
        var c = AddCard(p, Loc.T("Built-in presets"));
        var wrap = new WrapPanel { Margin = new Thickness(10, 12, 10, 10) };
        foreach (var name in Presets.BuiltIn)
        {
            var n = name;
            var look = Presets.Get(n);
            look.Items = S.Items.Take(7).ToList();
            var tile = new StackPanel { Width = 198 };
            var pic = new Border { CornerRadius = new CornerRadius(10), Height = 88, ClipToBounds = true, Child = new DockPreview(look, false) };
            pic.Clip = new RectangleGeometry(new Rect(0, 0, 198, 88), 10, 10);
            tile.Children.Add(pic);
            tile.Children.Add(new TextBlock { Text = Loc.T(n), FontSize = 13, Margin = new Thickness(2, 7, 0, 2) });
            var b = new Button { Content = tile, ToolTip = Loc.F("Apply the {0} look. Your items, displays and shortcuts are kept.", Loc.T(n)), Margin = new Thickness(4) };
            b.SetResourceReference(StyleProperty, "Bare");
            b.Click += delegate { S.ApplyPreset(Presets.Get(n)); App.Changed(); };
            wrap.Children.Add(b);
        }
        Add(c, wrap, Loc.T("built-in presets ") + string.Join(" ", Presets.BuiltIn));

        c = AddCard(p, Loc.T("Your presets"));
        var nameBox = new TextBox { Width = 220 };
        var list = new ListBox { Height = 150, Margin = new Thickness(12, 10, 12, 6) };
        Action reload = () =>
        {
            var sel = list.SelectedItem as string;
            list.Items.Clear();
            foreach (var n in Store.CustomPresets()) list.Items.Add(n);
            if (sel != null && list.Items.Contains(sel)) list.SelectedItem = sel;
        };
        list.SelectionChanged += delegate { if (list.SelectedItem != null) nameBox.Text = (string)list.SelectedItem; };
        Func<string> selected = () =>
        {
            var n = list.SelectedItem as string;
            if (n == null) throw new InvalidOperationException(Loc.T("Select a preset in the list first."));
            return n;
        };
        Row(c, Loc.T("Save the current look as a preset"), Loc.T("Saves appearance, layout, animation and behavior settings under this name."),
            Hor(nameBox, Btn(Loc.T("Save"), () => { Store.SavePreset(nameBox.Text, S); reload(); list.SelectedItem = nameBox.Text.Trim(); }, true)));
        Add(c, list, Loc.T("custom saved presets list"));
        var actions = Hor(
            Btn(Loc.T("Apply"), () => { S.ApplyPreset(Store.LoadPreset(selected())); App.Changed(); }, true),
            Btn(Loc.T("Rename to Name Above"), () => { Store.RenamePreset(selected(), nameBox.Text); reload(); }),
            Btn(Loc.T("Delete"), () => { var n = selected(); if (Confirm(Loc.F("Delete the preset “{0}”?", n))) { Store.DeletePreset(n); reload(); } }),
            Btn(Loc.T("Export…"), () =>
            {
                var n = selected();
                var dlg = new Microsoft.Win32.SaveFileDialog { FileName = n + ".json", Filter = Loc.T("Liquid Dock preset (*.json)|*.json") };
                if (dlg.ShowDialog(this) == true) Store.ExportPreset(Store.LoadPreset(n), dlg.FileName);
            }),
            Btn(Loc.T("Import…"), () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Loc.T("Liquid Dock preset (*.json)|*.json|All files|*.*") };
                if (dlg.ShowDialog(this) != true) return;
                string name = Store.ImportPreset(dlg.FileName);
                reload();
                list.SelectedItem = name;
            }));
        actions.Margin = new Thickness(10, 4, 16, 14);
        Add(c, actions, Loc.T("apply rename delete export import preset"));
        reload();
    }

    // ---------- Items editor ----------
    class ItemsEditor : Grid
    {
        readonly SettingsWindow w;
        readonly ListBox list = new ListBox { Height = 330, AllowDrop = true };
        readonly StackPanel details = new StackPanel { Margin = new Thickness(18, 4, 4, 4) };
        string shown;
        Point dragStart;
        ItemSpec dragSpec;

        Settings S { get { return App.S; } }

        public ItemsEditor(SettingsWindow w)
        {
            this.w = w;
            Margin = new Thickness(12);
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel();
            left.Children.Add(list);
            var add = new Button { Content = Loc.T("+  Add"), Margin = new Thickness(0, 8, 6, 0) };
            add.SetResourceReference(StyleProperty, "AccentButton");
            add.Click += delegate { AddMenu(add).IsOpen = true; };
            left.Children.Add(Hor(add, Tool("", Loc.T("Remove"), Remove), Tool("", Loc.T("Move up"), () => Move(-1)), Tool("", Loc.T("Move down"), () => Move(1))));
            Children.Add(left);
            var scroll = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 380 };
            SetColumn(scroll, 1);
            Children.Add(scroll);
            list.SelectionChanged += delegate { ShowDetails(); };
            list.PreviewMouseLeftButtonDown += (o, e) => { dragStart = e.GetPosition(list); dragSpec = SpecAt(e.OriginalSource as DependencyObject); };
            list.PreviewMouseMove += (o, e) =>
            {
                if (dragSpec == null || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(list);
                if (Math.Abs(p.Y - dragStart.Y) < 6 && Math.Abs(p.X - dragStart.X) < 6) return;
                var spec = dragSpec; dragSpec = null;
                DragDrop.DoDragDrop(list, new DataObject("LiquidDock.Item", spec), DragDropEffects.Move);
            };
            list.DragOver += (o, e) =>
            {
                e.Effects = e.Data.GetDataPresent("LiquidDock.Item") ? DragDropEffects.Move : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
                e.Handled = true;
            };
            list.Drop += (o, e) =>
            {
                var target = SpecAt(e.OriginalSource as DependencyObject);
                int at = target == null ? S.Items.Count : S.Items.IndexOf(target);
                var spec = e.Data.GetData("LiquidDock.Item") as ItemSpec;
                if (spec != null)
                {
                    int old = S.Items.IndexOf(spec);
                    if (old < 0 || spec == target) return;
                    S.Items.RemoveAt(old);
                    if (at > old) at--;
                    S.Items.Insert(Math.Max(0, Math.Min(at, S.Items.Count)), spec);
                    Select(spec);
                }
                else
                {
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files == null) return;
                    foreach (var f in files) S.Items.Insert(Math.Max(0, Math.Min(at++, S.Items.Count)), new ItemSpec { Kind = ItemKind.App, Path = f });
                }
                App.Changed();
            };
            Refresh();
        }

        static Button Tool(string glyph, string tip, Action click)
        {
            var t = new TextBlock { Text = glyph, FontSize = 13 };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            var b = new Button { Content = t, ToolTip = tip, Margin = new Thickness(0, 8, 6, 0), Padding = new Thickness(10, 7, 10, 7) };
            b.Click += delegate { click(); };
            return b;
        }

        static ItemSpec SpecAt(DependencyObject d)
        {
            while (d != null && !(d is ListBoxItem)) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d == null ? null : ((ListBoxItem)d).Tag as ItemSpec;
        }

        static string Describe(ItemSpec s)
        {
            switch (s.Kind)
            {
                case ItemKind.App: return Shell.IsFile(s.Path) ? s.Path : Loc.T("App");
                case ItemKind.Divider: return s.Line ? Loc.T("Divider") : Loc.T("Spacer");
                case ItemKind.Folder: return Loc.T("Folder  ·  ") + (s.Children == null ? 0 : s.Children.Count) + Loc.T(" apps");
                case ItemKind.Clock: return Loc.T("Widget  ·  clock");
                case ItemKind.Battery: return Loc.T("Widget  ·  battery");
                case ItemKind.ControlCenter: return Loc.T("Quick settings panel");
                case ItemKind.SystemTray: return Loc.T("Open tray apps and hidden icons");
                case ItemKind.Notifications: return Loc.T("Open the Windows Notification Center");
                case ItemKind.Launcher: return Loc.T("Search and open applications");
                default: return Loc.T("Widget  ·  now playing");
            }
        }

        static string NameOf(ItemSpec s)
        {
            if (!string.IsNullOrWhiteSpace(s.Name)) return s.Name;
            switch (s.Kind)
            {
                case ItemKind.App: return Shell.DisplayName(s.Path);
                case ItemKind.Divider: return Loc.T("Divider");
                case ItemKind.Folder: return Loc.T("Folder");
                case ItemKind.Clock: return Loc.T("Clock");
                case ItemKind.Battery: return Loc.T("Battery");
                case ItemKind.ControlCenter: return Loc.T("Control Center");
                case ItemKind.SystemTray: return Loc.T("System tray");
                case ItemKind.Notifications: return Loc.T("Notification Center");
                case ItemKind.Launcher: return Loc.T("Applications");
                default: return Loc.T("Now Playing");
            }
        }

        string Signature() { return string.Join("|", S.Items.Select(s => RuntimeHelpers.GetHashCode(s) + ":" + s.Name + ":" + s.Line + ":" + (s.Children == null ? 0 : s.Children.Count))); }

        public void Refresh()
        {
            string sig = Signature();
            if (sig == shown) return;
            shown = sig;
            var sel = list.SelectedItem is ListBoxItem ? ((ListBoxItem)list.SelectedItem).Tag as ItemSpec : null;
            list.Items.Clear();
            foreach (var s in S.Items)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var img = new Image { Source = DockCore.TileImage(s, Theme.Light), Width = 26, Height = 26, Margin = new Thickness(0, 0, 10, 0) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                g.Children.Add(img);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = NameOf(s), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = Describe(s), FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
                SetColumn(text, 1);
                g.Children.Add(text);
                list.Items.Add(new ListBoxItem { Content = g, Tag = s });
            }
            if (sel != null && S.Items.Contains(sel)) Select(sel); else ShowDetails();
        }

        void Select(ItemSpec s)
        {
            foreach (ListBoxItem li in list.Items) if (li.Tag == s) { list.SelectedItem = li; li.BringIntoView(); return; }
        }

        ItemSpec Selected { get { var li = list.SelectedItem as ListBoxItem; return li == null ? null : li.Tag as ItemSpec; } }

        void Insert(ItemSpec spec)
        {
            var sel = Selected;
            int at = sel == null ? S.Items.Count : S.Items.IndexOf(sel) + 1;
            S.Items.Insert(Math.Max(0, Math.Min(at, S.Items.Count)), spec);
            App.Changed();
            Select(spec);
        }

        void Remove()
        {
            var s = Selected;
            if (s == null) return;
            int i = S.Items.IndexOf(s);
            S.Items.Remove(s);
            App.Changed();
            if (S.Items.Count > 0) Select(S.Items[Math.Min(i, S.Items.Count - 1)]);
        }

        void Move(int d)
        {
            var s = Selected;
            if (s == null) return;
            int i = S.Items.IndexOf(s), j = i + d;
            if (j < 0 || j >= S.Items.Count) return;
            S.Items.RemoveAt(i);
            S.Items.Insert(j, s);
            App.Changed();
            Select(s);
        }

        static IEnumerable<string> PickFiles(Window owner)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Loc.T("Choose apps, shortcuts or files"), Filter = Loc.T("Apps and shortcuts|*.exe;*.lnk;*.url;*.appref-ms;*.bat;*.cmd|All files|*.*") };
            return dlg.ShowDialog(owner) == true ? dlg.FileNames : new string[0];
        }

        ContextMenu AddMenu(FrameworkElement anchor)
        {
            var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            Action<ItemsControl, string, Action> add = (parent, h, a) => { var mi = new MenuItem { Header = h }; if (a != null) mi.Click += delegate { a(); }; parent.Items.Add(mi); };
            add(m, Loc.T("Application or File…"), () => { foreach (var f in PickFiles(w)) Insert(new ItemSpec { Kind = ItemKind.App, Path = f }); });
            var running = new MenuItem { Header = Loc.T("Running App") };
            var groups = App.Dock == null ? new List<AppGroup>() : App.Dock.Core.Groups;
            foreach (var g in groups.Where(g => !S.Items.Any(i => i.Kind == ItemKind.App && g.Keys.Contains(i.Path))))
            {
                var path = g.Path;
                add(running, Shell.DisplayName(path), () => Insert(new ItemSpec { Kind = ItemKind.App, Path = path }));
            }
            running.IsEnabled = running.Items.Count > 0;
            m.Items.Add(running);
            m.Items.Add(new Separator());
            add(m, Loc.T("Divider"), () => Insert(new ItemSpec { Kind = ItemKind.Divider }));
            add(m, Loc.T("Folder"), () => Insert(new ItemSpec { Kind = ItemKind.Folder, Children = new List<ItemSpec>() }));
            m.Items.Add(new Separator());
            add(m, Loc.T("Clock Widget"), () => Insert(new ItemSpec { Kind = ItemKind.Clock }));
            add(m, Loc.T("Battery Widget"), () => Insert(new ItemSpec { Kind = ItemKind.Battery }));
            add(m, Loc.T("Now Playing Widget"), () => Insert(new ItemSpec { Kind = ItemKind.Media }));
            add(m, Loc.T("Control Center"), () => Insert(new ItemSpec { Kind = ItemKind.ControlCenter }));
            add(m, Loc.T("System tray"), () => Insert(new ItemSpec { Kind = ItemKind.SystemTray }));
            add(m, Loc.T("Notification Center"), () => Insert(new ItemSpec { Kind = ItemKind.Notifications }));
            add(m, Loc.T("Applications"), () => Insert(new ItemSpec { Kind = ItemKind.Launcher }));
            return m;
        }

        TextBlock Label(string t, double top = 12)
        {
            var l = new TextBlock { Text = t, FontSize = 12, Margin = new Thickness(0, top, 0, 5) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
            return l;
        }

        void ShowDetails()
        {
            details.Children.Clear();
            var s = Selected;
            if (s == null)
            {
                details.Children.Add(Label(Loc.T("Select an item to edit it, or use + Add."), 4));
                return;
            }
            details.Children.Add(new TextBlock { Text = NameOf(s), FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            details.Children.Add(Label(Describe(s), 2));
            if (s.Kind != ItemKind.Divider)
            {
                details.Children.Add(Label(Loc.T("Label (leave empty for the automatic name)")));
                var name = new TextBox { Text = s.Name ?? "", MaxWidth = 320, HorizontalAlignment = HorizontalAlignment.Left, Width = 280 };
                name.TextChanged += delegate { s.Name = name.Text.Trim() == "" ? null : name.Text; shown = null; App.Changed(); };
                details.Children.Add(name);
            }
            switch (s.Kind)
            {
                case ItemKind.App:
                    details.Children.Add(Label(Loc.T("Opens")));
                    details.Children.Add(new TextBlock { Text = s.Path, TextWrapping = TextWrapping.Wrap, FontSize = 12, MaxWidth = 320, HorizontalAlignment = HorizontalAlignment.Left });
                    var change = new Button { Content = Loc.T("Change…"), Margin = new Thickness(0, 10, 6, 0) };
                    change.Click += delegate
                    {
                        var f = PickFiles(w).FirstOrDefault();
                        if (f == null) return;
                        s.Path = f; s.Name = null;
                        App.Changed();
                        ShowDetails();
                    };
                    var panel = Hor(change);
                    if (Shell.IsFile(s.Path))
                    {
                        var reveal = new Button { Content = Loc.T("Show in File Explorer"), Margin = new Thickness(0, 10, 6, 0) };
                        reveal.Click += delegate { Process.Start("explorer.exe", "/select,\"" + s.Path + "\""); };
                        panel.Children.Add(reveal);
                    }
                    details.Children.Add(panel);
                    break;

                case ItemKind.Divider:
                    var line = new ToggleButton { IsChecked = s.Line, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
                    line.SetResourceReference(StyleProperty, "Switch");
                    RoutedEventHandler h = delegate { s.Line = line.IsChecked == true; App.Changed(); };
                    line.Checked += h; line.Unchecked += h;
                    details.Children.Add(Label(Loc.T("Show line")));
                    details.Children.Add(line);
                    details.Children.Add(Label(Loc.T("Width")));
                    var width = new Slider { Minimum = 2, Maximum = 80, Value = s.Width, Width = 240, HorizontalAlignment = HorizontalAlignment.Left, TickFrequency = 1, IsSnapToTickEnabled = true };
                    var wl = new TextBlock { Text = Math.Round(s.Width) + Loc.T(" px"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    width.ValueChanged += delegate { s.Width = width.Value; wl.Text = Math.Round(s.Width) + Loc.T(" px"); App.Changed(); };
                    details.Children.Add(Hor(width, wl));
                    details.Children.Add(Label(Loc.T("Tip: in the dock, drag a divider sideways to move it, or up and down to resize all icons.")));
                    break;

                case ItemKind.Folder:
                    if (s.Children == null) s.Children = new List<ItemSpec>();
                    details.Children.Add(Label(Loc.T("Apps in this folder")));
                    var kids = new ListBox { Height = 150, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Stretch };
                    Action fill = () =>
                    {
                        kids.Items.Clear();
                        foreach (var k in s.Children)
                        {
                            var row = Hor(new Image { Source = Shell.Icon(k.Path), Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0) }, new TextBlock { Text = NameOf(k), VerticalAlignment = VerticalAlignment.Center });
                            kids.Items.Add(new ListBoxItem { Content = row, Tag = k });
                        }
                    };
                    fill();
                    details.Children.Add(kids);
                    Func<ItemSpec> kid = () => kids.SelectedItem is ListBoxItem ? ((ListBoxItem)kids.SelectedItem).Tag as ItemSpec : null;
                    var addKid = new Button { Content = Loc.T("Add Apps…"), Margin = new Thickness(0, 8, 6, 0) };
                    addKid.Click += delegate { foreach (var f in PickFiles(w)) s.Children.Add(new ItemSpec { Kind = ItemKind.App, Path = f }); App.Changed(); fill(); };
                    Action<int> moveKid = d =>
                    {
                        var k = kid();
                        if (k == null) return;
                        int i = s.Children.IndexOf(k), j = i + d;
                        if (j < 0 || j >= s.Children.Count) return;
                        s.Children.RemoveAt(i); s.Children.Insert(j, k);
                        App.Changed(); fill(); kids.SelectedIndex = j;
                    };
                    details.Children.Add(Hor(addKid,
                        Tool("", Loc.T("Remove from folder"), () => { var k = kid(); if (k != null) { s.Children.Remove(k); App.Changed(); fill(); } }),
                        Tool("", Loc.T("Move up"), () => moveKid(-1)), Tool("", Loc.T("Move down"), () => moveKid(1))));
                    break;

                case ItemKind.Clock:
                    details.Children.Add(Label(Loc.T("Shows the time. Click it in the dock for a large clock with the date.")));
                    break;
                case ItemKind.Battery:
                    details.Children.Add(Label(Widgets.HasBattery || SystemParameters.PowerLineStatus != PowerLineStatus.Online
                        ? Loc.T("Shows the battery level. Click it in the dock for details.") : Loc.T("This PC has no battery, so the widget shows “AC”.")));
                    break;
                case ItemKind.Media:
                    details.Children.Add(Label(Loc.T("Shows what's playing in any app that supports Windows media controls (Spotify, browsers, Media Player…). Click for album art and play / pause / skip.")));
                    break;
                case ItemKind.SystemTray:
                    details.Children.Add(Label(Loc.T("Click in the dock to open the native Windows hidden-icons popup. The full taskbar stays out of the way.")));
                    break;
                case ItemKind.Notifications:
                    details.Children.Add(Label(Loc.T("Click in the dock to open the Windows Notification Center and calendar (Win+N).")));
                    break;
                case ItemKind.ControlCenter:
                    details.Children.Add(Label(Loc.T("Click it in the dock for Wi-Fi, Bluetooth, sound, brightness and other quick settings. Choose the controls on the Control Center page.")));
                    break;
            }
        }
    }
}
