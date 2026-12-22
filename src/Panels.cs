// Widgets (clock, battery, now playing) and the animated glass panels for folders and expanded widgets.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Forms = System.Windows.Forms;

static class Widgets
{
    public static event Action Changed = delegate { };
    public static bool HasBattery, Charging, HasMedia, Playing;
    public static int Battery = -1, MinutesLeft = -1;
    public static string Title, Artist, Source;
    public static ImageSource Art;

    static DispatcherTimer clock, battery;
    static bool wantClock, wantBattery, wantMedia, paused, mediaStarting;
    static GlobalSystemMediaTransportControlsSessionManager mgr;
    static GlobalSystemMediaTransportControlsSession session;
    static int refreshId;

    // Only the widgets actually on the dock run their timers / subscriptions.
    public static void Ensure(IEnumerable<ItemKind> kinds)
    {
        var k = kinds.ToList();
        wantClock = k.Contains(ItemKind.Clock); wantBattery = k.Contains(ItemKind.Battery); wantMedia = k.Contains(ItemKind.Media);
        Apply();
    }

    public static void Pause(bool p) { paused = p; Apply(); }

    static void Apply()
    {
        if (clock == null)
        {
            clock = new DispatcherTimer(DispatcherPriority.Background);
            clock.Tick += delegate { clock.Interval = UntilNextMinute(); Changed(); };
            battery = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
            battery.Tick += delegate { ReadBattery(); };
        }
        if (wantClock && !paused) { if (!clock.IsEnabled) { clock.Interval = UntilNextMinute(); clock.Start(); } }
        else clock.Stop();
        if (wantBattery && !paused) { if (!battery.IsEnabled) { ReadBattery(); battery.Start(); } }
        else battery.Stop();
        if (wantMedia && mgr == null && !mediaStarting) StartMedia();
    }

    static TimeSpan UntilNextMinute()
    {
        var n = DateTime.Now;
        return TimeSpan.FromMilliseconds(Math.Max(200, (60 - n.Second) * 1000 - n.Millisecond + 50));
    }

    public static void ReadBattery()
    {
        var ps = Forms.SystemInformation.PowerStatus;
        bool has = (ps.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) == 0 && ps.BatteryChargeStatus != Forms.BatteryChargeStatus.Unknown;
        int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
        bool ch = ps.PowerLineStatus == Forms.PowerLineStatus.Online;
        int left = ps.BatteryLifeRemaining > 0 ? ps.BatteryLifeRemaining / 60 : -1;
        if (has == HasBattery && pct == Battery && ch == Charging && left == MinutesLeft) return;
        HasBattery = has; Battery = pct; Charging = ch; MinutesLeft = left;
        Changed();
    }

    static void Post(Action a) { var app = Application.Current; if (app != null) app.Dispatcher.BeginInvoke(a); }

    // The split system .winmd files don't match the BCL's WinRT await helpers, so complete operations by hand.
    public static Task<T> Await<T>(Windows.Foundation.IAsyncOperation<T> op)
    {
        var tcs = new TaskCompletionSource<T>();
        op.Completed = (o, status) =>
        {
            if (status == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
            else if (status == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
            else tcs.TrySetCanceled();
        };
        return tcs.Task;
    }

    public static Task Await(Windows.Foundation.IAsyncAction op)
    {
        var tcs = new TaskCompletionSource<bool>();
        op.Completed = (o, status) =>
        {
            if (status == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(true);
            else if (status == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
            else tcs.TrySetCanceled();
        };
        return tcs.Task;
    }

    // The Control Center shows Now Playing even when the dock has no media widget.
    public static void WantMedia() { if (mgr == null && !mediaStarting) StartMedia(); }

    static async void StartMedia()
    {
        mediaStarting = true;
        try
        {
            mgr = await Await(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            mgr.CurrentSessionChanged += (s, e) => Post(Hook);
            Hook();
        }
        catch (Exception e) { Store.Log("media controls unavailable: " + e.Message); }
        mediaStarting = false;
    }

    static void Hook()
    {
        if (session != null) { session.MediaPropertiesChanged -= OnProps; session.PlaybackInfoChanged -= OnPlayback; }
        session = mgr.GetCurrentSession();
        if (session != null) { session.MediaPropertiesChanged += OnProps; session.PlaybackInfoChanged += OnPlayback; }
        Refresh();
    }

    static void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) { Post(Refresh); }
    static void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) { Post(Refresh); }

    static async void Refresh()
    {
        int id = ++refreshId;
        var s = session;
        if (s == null) { HasMedia = Playing = false; Title = Artist = Source = null; Art = null; Changed(); return; }
        try
        {
            var props = await Await(s.TryGetMediaPropertiesAsync());
            if (id != refreshId) return;
            var info = s.GetPlaybackInfo();
            Playing = info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            Title = props.Title; Artist = props.Artist; Source = s.SourceAppUserModelId;
            HasMedia = !string.IsNullOrEmpty(Title);
            ImageSource art = null;
            if (props.Thumbnail != null)
            {
                var stream = await Await(props.Thumbnail.OpenReadAsync());
                var reader = new DataReader(stream.GetInputStreamAt(0));
                uint n = await Await(reader.LoadAsync((uint)Math.Min(stream.Size, 16 << 20)));
                var bytes = new byte[n];
                reader.ReadBytes(bytes);
                ((IDisposable)reader).Dispose();
                ((IDisposable)stream).Dispose();
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 256; bi.StreamSource = new MemoryStream(bytes); bi.EndInit();
                bi.Freeze();
                art = bi;
            }
            if (id != refreshId) return;
            Art = art;
            Changed();
        }
        catch (Exception e) { Store.Log("media refresh: " + e.Message); }
    }

    internal static double Position(double position, double duration, double age, double rate, bool playing)
    {
        if (!(duration > 0 && duration < TimeSpan.MaxValue.TotalSeconds && position >= 0 && position <= duration))
            return -1;
        if (playing && rate > 0 && rate < double.PositiveInfinity)
            position += Math.Max(0, age) * rate;
        return Math.Min(duration, position);
    }

    internal static double Progress(out double duration)
    {
        duration = 0;
        var current = session;
        if (current == null || !HasMedia) return -1;
        try
        {
            var t = current.GetTimelineProperties();
            var info = current.GetPlaybackInfo();
            duration = t.EndTime.TotalSeconds - t.StartTime.TotalSeconds;
            return Position(t.Position.TotalSeconds - t.StartTime.TotalSeconds, duration,
                (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds, info.PlaybackRate ?? 1,
                info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
        }
        catch { return -1; }
    }

    public static async void PlayPause() { try { if (session != null) await Await(session.TryTogglePlayPauseAsync()); } catch { } }
    public static async void Next() { try { if (session != null) await Await(session.TrySkipNextAsync()); } catch { } }
    public static async void Previous() { try { if (session != null) await Await(session.TrySkipPreviousAsync()); } catch { } }
}

class PanelStyle
{
    public double Radius = 22, Tint = 0.5;
    public Thickness Padding = new Thickness(18, 16, 18, 16);
    public bool Fluid; // the card springs to new heights as its content changes
    public bool Backdrop = true;
    public bool Compact;
    public double Gap = 10;
    public double BlurStrength = 1;
    public double? OpacityOverride;
}

// Measures its content at its natural height and reports changes, so the panel can animate to it.
class FluidHost : Decorator
{
    public double Natural;
    public event Action Resized = delegate { };

    public FluidHost() { ClipToBounds = true; }

    protected override Size MeasureOverride(Size c)
    {
        Child.Measure(new Size(c.Width, double.PositiveInfinity));
        var d = Child.DesiredSize;
        if (d.Height != Natural) { Natural = d.Height; Resized(); }
        return new Size(d.Width, Math.Min(d.Height, c.Height));
    }

    protected override Size ArrangeOverride(Size s) { Child.Arrange(new Rect(0, 0, s.Width, Math.Max(s.Height, Natural))); return s; }
}

// A floating glass card that springs open from a dock icon and closes when it loses focus.
class GlassPanel : Window
{
    double M { get { return st.Compact || !st.Backdrop ? 2 : 18; } }
    readonly PanelStyle st;
    readonly Glass glass;
    readonly Grid card;
    readonly GlassBackdrop backdrop;
    readonly FluidHost fluid;
    readonly ScaleTransform zoom = new ScaleTransform(1, 1);
    readonly Animator anim;
    readonly N.RECT anchor;
    readonly Edge edge;
    readonly MonitorInfo mon;
    Anim open = new Anim(0), height;
    double anchorY; // icon centre, in window DIPs
    IntPtr hwnd;
    bool closing, closed;
    public event Action Done = delegate { };
    public Func<bool> Back; // Escape goes back first when this returns true
    bool passive;
#if MANAGED_TRAY
    TrayPanelWatcher trayWatcher;
#endif

    public void ActivateForInput()
    {
        passive = false;
        if (!Activate() && hwnd != IntPtr.Zero) Apps.Focus(hwnd);
    }

    public GlassPanel(FrameworkElement content, N.RECT anchorPx, Edge edge, MonitorInfo mon, PanelStyle style = null, bool passive = false)
    {
        this.anchor = anchorPx; this.edge = edge; this.mon = mon; this.passive = passive;
        ShowActivated = !passive;
        st = style ?? new PanelStyle();
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize; Title = "Liquid Dock";
        glass = st.Backdrop ? Glass.Create(true) : null;
        if (glass != null) new WindowInteropHelper(this).Owner = glass.Hwnd;
        card = new Grid { Margin = new Thickness(M), RenderTransform = zoom, Opacity = 0 };
        card.RenderTransformOrigin = edge == Edge.Bottom ? new Point(0.5, 1) : edge == Edge.Top ? new Point(0.5, 0) : edge == Edge.Left ? new Point(0, 0.5) : new Point(1, 0.5);
        if (st.Backdrop)
        {
            backdrop = new GlassBackdrop { Radius = st.Radius, MinTint = st.Tint, BlurBehind = glass != null && st.BlurStrength > 0 && Theme.Transparency, OpacityOverride = st.OpacityOverride };
            card.Children.Add(backdrop);
        }
        if (st.Fluid) fluid = new FluidHost { Child = content };
        card.Children.Add(new Border { Padding = st.Padding, Child = fluid ?? (UIElement)content });
        card.SetResourceReference(TextElement.ForegroundProperty, "Text");
        Content = card;
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double extra = st.Backdrop && !st.Compact ? 2 * M : 0; // DesiredSize already includes the grid margin.
        Width = Math.Ceiling(card.DesiredSize.Width + extra);
        Height = Math.Ceiling(card.DesiredSize.Height + extra);
        if (fluid != null)
        {
            // The window covers all the room the card may grow into; its empty part is transparent and lets clicks through.
            double room = (edge == Edge.Bottom ? anchor.Top - mon.Work.Top : edge == Edge.Top ? mon.Work.Bottom - anchor.Bottom : mon.Work.Height) / mon.Scale - 12;
            Height = Math.Max(Height, Math.Floor(Math.Min(room, 940)));
            card.VerticalAlignment = edge == Edge.Bottom ? VerticalAlignment.Bottom : VerticalAlignment.Top; // side docks: Render keeps it level with the icon
            anchorY = Height / 2;
            height = new Anim(fluid.Natural);
            card.Height = CardHeight;
            fluid.Resized += () => { height.T = fluid.Natural; anim.Kick(); };
        }
        anim = new Animator(Step, Render);
        if (backdrop != null)
        {
            Action restyle = backdrop.InvalidateVisual; // light/dark can change while the panel is open
            App.SettingsChanged += restyle;
            Closed += delegate { App.SettingsChanged -= restyle; };
        }
        SourceInitialized += delegate
        {
            hwnd = new WindowInteropHelper(this).Handle;
            if (passive) N.AddExStyle(hwnd, N.WS_EX_NOACTIVATE | N.WS_EX_TOOLWINDOW);
            Place();
        };
        Deactivated += delegate
        {
#if MANAGED_TRAY
            if (content is ManagedTrayView) return; // callback apps may legitimately take foreground
#endif
            var picker = content as WindowPicker;
            if (picker == null || !picker.MenuOpen) Dismiss();
        };
        PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { if (Back == null || !Back()) Dismiss(); e.Handled = true; } };
        Loaded += delegate
        {
            open.T = 1; anim.Kick();
#if MANAGED_TRAY
            var trayView = content as ManagedTrayView;
            if (trayView != null)
            {
                trayWatcher = new TrayPanelWatcher(card, anchor, Dismiss);
                trayView.Interacting = trayWatcher.Callback;
                Closed += delegate { if(trayWatcher != null) trayWatcher.Dispose(); trayView.Interacting = delegate { }; };
            }
#endif
            // A panel that never gets focus would never get Deactivated, so make sure it does.
            if (!passive && !IsActive) Dispatcher.BeginInvoke(new Action(() => { if (!passive && !IsActive && hwnd != IntPtr.Zero) Apps.Focus(hwnd); }), System.Windows.Threading.DispatcherPriority.Input);
        };
    }

    void Place()
    {
        double k = mon.Scale;
        int w = (int)Math.Round(Width * k), h = (int)Math.Round(Height * k), m = (int)Math.Round(M * k), gap = (int)Math.Round(st.Gap * k);
        int cx = (anchor.Left + anchor.Right) / 2, cy = (anchor.Top + anchor.Bottom) / 2, x, y;
        if (edge == Edge.Bottom) { x = cx - w / 2; y = anchor.Top - h + m - gap; }
        else if (edge == Edge.Top) { x = cx - w / 2; y = anchor.Bottom - m + gap; }
        else if (edge == Edge.Left) { x = anchor.Right - m + gap; y = cy - h / 2; }
        else { x = anchor.Left - w + m - gap; y = cy - h / 2; }
        x = Math.Max(mon.Work.Left - m, Math.Min(mon.Work.Right - w + m, x));
        y = Math.Max(mon.Work.Top - m, Math.Min(mon.Work.Bottom - h + m, y));
        anchorY = (cy - y) / k;
        N.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, N.SWP_NOZORDER | N.SWP_NOACTIVATE);
        if (glass != null)
        {
            N.RECT r; N.GetWindowRect(hwnd, out r);
            glass.Place(r, true);
        }
    }

    public void Dismiss()
    {
        if (closing) return;
        closing = true;
#if MANAGED_TRAY
        if (trayWatcher != null) trayWatcher.Dispose();
#endif
        open.T = 0;
        anim.Kick();
    }

    double CardHeight { get { return Math.Max(0, height.X) + st.Padding.Top + st.Padding.Bottom; } }

    bool Step(double dt)
    {
        bool busy = Motion.Run(ref open, dt, App.S);
        if (fluid != null) busy |= Motion.Run(ref height, dt, App.S);
        if (closing && Math.Abs(open.X) < 0.02 && !closed)
        {
            closed = true;
            Dispatcher.BeginInvoke(new Action(() => { anim.Stop(); if (glass != null) glass.Dispose(); Close(); Done(); }));
        }
        return busy || (closing && !closed);
    }

    void Render()
    {
        if (closed) return;
        double x = open.X, s = 0.9 + 0.1 * x, a = Math.Max(0, Math.Min(1, x));
        zoom.ScaleX = zoom.ScaleY = s;
        card.Opacity = a;
        double w = card.ActualWidth, h = card.ActualHeight, top = M;
        if (fluid != null)
        {
            h = CardHeight;
            card.Height = h;
            if (edge == Edge.Bottom) top = Height - M - h;
            else if (edge == Edge.Left || edge == Edge.Right)
            {
                top = Math.Max(M, Math.Min(Height - M - h, anchorY - h / 2));
                card.Margin = new Thickness(M, top, M, 0);
            }
        }
        if (glass == null || w == 0) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var o = new Point(M + w * card.RenderTransformOrigin.X, top + h * card.RenderTransformOrigin.Y);
        var r = new Rect(o.X + (M - o.X) * s, o.Y + (top - o.Y) * s, w * s, h * s);
        glass.Update(r, st.Radius * s, dpi, a * st.BlurStrength, Theme.Transparency);
    }
}

static class PanelContent
{
    static TextBlock Heading(string t) { return new TextBlock { Text = t, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 12) }; }

    static TextBlock Line(string t, double size, string brush = "Text2")
    {
        var tb = new TextBlock { Text = t, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 };
        tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return tb;
    }

    public static FrameworkElement Stack(ItemSpec folder, Action close)
    {
        var outer = new StackPanel { MinWidth = 220 };
        outer.Children.Add(Heading(string.IsNullOrWhiteSpace(folder.Name) ? Loc.T("Folder") : folder.Name));
        var kids = folder.Children ?? new List<ItemSpec>();
        if (kids.Count == 0)
        {
            var hint = Line(Loc.T("This folder is empty. Drag apps onto it in the dock, or add them in Settings → Items."), 12.5);
            hint.TextWrapping = TextWrapping.Wrap; hint.MaxWidth = 240;
            outer.Children.Add(hint);
            return outer;
        }
        var grid = new UniformGrid { Columns = Math.Min(4, kids.Count) };
        foreach (var spec in kids)
        {
            var sp = spec;
            string name = string.IsNullOrWhiteSpace(sp.Name) ? Shell.DisplayName(sp.Path) : sp.Name;
            var tile = new StackPanel { Width = 86 };
            tile.Children.Add(new Image { Source = Shell.Icon(sp.Path), Width = 56, Height = 56, Margin = new Thickness(0, 4, 0, 6) });
            tile.Children.Add(new TextBlock { Text = name, FontSize = 11.5, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.HighQuality);
            var b = new Button { Content = tile, ToolTip = name };
            b.SetResourceReference(FrameworkElement.StyleProperty, "Tile");
            b.Click += delegate
            {
                try { Shell.Launch(sp.Path); }
                catch (Exception e) { MessageBox.Show(Loc.T("Couldn't open ") + name + ".\n\n" + e.Message, "Liquid Dock"); }
                close();
            };
            var menu = new ContextMenu();
            var rm = new MenuItem { Header = Loc.T("Remove from Folder") };
            rm.Click += delegate { folder.Children.Remove(sp); App.Changed(); close(); };
            menu.Items.Add(rm);
            b.ContextMenu = menu;
            grid.Children.Add(b);
        }
        outer.Children.Add(grid);
        return outer;
    }

    // Draws a widget tile at any size, refreshed while the panel is open.
    class TileView : FrameworkElement
    {
        readonly DockItem item;
        public TileView(ItemKind kind, double size) { item = new DockItem { Kind = kind }; Width = Height = size; }
        protected override void OnRender(DrawingContext dc) { DockCore.DrawTile(dc, item, new Rect(0, 0, ActualWidth, ActualHeight), Theme.Light, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
    }

    static FrameworkElement Live(FrameworkElement root, Action update, TimeSpan? tick = null)
    {
        Action handler = () => update();
        DispatcherTimer t = null;
        root.Loaded += delegate
        {
            Widgets.Changed += handler;
            if (tick != null) { t = new DispatcherTimer { Interval = tick.Value }; t.Tick += delegate { update(); }; t.Start(); }
        };
        root.Unloaded += delegate { Widgets.Changed -= handler; if (t != null) t.Stop(); };
        update();
        return root;
    }

    public static FrameworkElement Clock()
    {
        var face = new TileView(ItemKind.Clock, 132);
        var time = new TextBlock { FontSize = 34, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var date = Line("", 13); date.HorizontalAlignment = HorizontalAlignment.Center;
        var root = new StackPanel { MinWidth = 220 };
        root.Children.Add(face); root.Children.Add(time); root.Children.Add(date);
        return Live(root, () => { var n = DateTime.Now; time.Text = n.ToString("T", Loc.Culture); date.Text = n.ToString("D", Loc.Culture); face.InvalidateVisual(); }, TimeSpan.FromSeconds(1));
    }

    public static FrameworkElement Battery()
    {
        Widgets.ReadBattery();
        var ring = new TileView(ItemKind.Battery, 120);
        var big = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 2) };
        var status = Line("", 13); status.HorizontalAlignment = HorizontalAlignment.Center;
        var root = new StackPanel { MinWidth = 220 };
        root.Children.Add(Heading(Loc.T("Battery"))); root.Children.Add(ring); root.Children.Add(big); root.Children.Add(status);
        return Live(root, () =>
        {
            ring.InvalidateVisual();
            big.Text = Widgets.HasBattery ? Widgets.Battery + "%" : Loc.T("AC power");
            status.Text = !Widgets.HasBattery ? Loc.T("This PC has no battery.") : Widgets.Charging ? Loc.T("Charging") :
                Widgets.MinutesLeft > 0 ? Widgets.MinutesLeft / 60 + Loc.T(" h ") + Widgets.MinutesLeft % 60 + Loc.T(" min remaining") : Loc.T("On battery");
        }, TimeSpan.FromSeconds(15));
    }

    static Button Glyph(string glyph, double size, Action click, string tip)
    {
        var b = new Button { Content = new TextBlock { Text = glyph, FontSize = size }, ToolTip = tip, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(10) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Bare");
        ((TextBlock)b.Content).SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        b.Click += delegate { click(); };
        return b;
    }

    static string Timestamp(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1 ? (int)t.TotalHours + t.ToString(@"\:mm\:ss") : t.ToString(@"m\:ss");
    }

    public static FrameworkElement Timeline()
    {
        var root = new StackPanel { Margin = new Thickness(0, 5, 0, 0), IsHitTestVisible = false };
        var track = new Grid { Height = 4 };
        var rail = new Border { CornerRadius = new CornerRadius(2), Opacity = .18 };
        var fill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        rail.SetResourceReference(Border.BackgroundProperty, "Text");
        fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        track.Children.Add(rail);
        track.Children.Add(fill);
        root.Children.Add(track);
        var labels = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        var left = new TextBlock { FontSize = 10, Opacity = .74 };
        var right = new TextBlock { FontSize = 10, Opacity = .74, HorizontalAlignment = HorizontalAlignment.Right };
        labels.Children.Add(left);
        labels.Children.Add(right);
        root.Children.Add(labels);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        Action update = () =>
        {
            double length;
            double elapsed = Widgets.Progress(out length);
            fill.Width = elapsed < 0 ? 0 : track.ActualWidth * elapsed / length;
            left.Text = elapsed < 0 ? "--:--" : Timestamp(elapsed);
            right.Text = elapsed < 0 ? "--:--" : Timestamp(length);
        };
        timer.Tick += delegate { update(); };
        root.Loaded += delegate { update(); timer.Start(); };
        root.Unloaded += delegate { timer.Stop(); };
        return root;
    }

    public static FrameworkElement Media()
    {
        var art = new Border { Width = 168, Height = 168, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Center };
        var title = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 2) };
        var artist = Line("", 13); artist.HorizontalAlignment = HorizontalAlignment.Center;
        var source = Line("", 11.5, "Text3"); source.HorizontalAlignment = HorizontalAlignment.Center;
        var play = Glyph("", 22, Widgets.PlayPause, Loc.T("Play / Pause"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Glyph("", 18, Widgets.Previous, Loc.T("Previous")));
        buttons.Children.Add(play);
        buttons.Children.Add(Glyph("", 18, Widgets.Next, Loc.T("Next")));
        var root = new StackPanel { Width = 240 };
        root.Children.Add(art); root.Children.Add(title); root.Children.Add(artist); root.Children.Add(source); root.Children.Add(Timeline()); root.Children.Add(buttons);
        var tile = new TileView(ItemKind.Media, 168);
        return Live(root, () =>
        {
            if (Widgets.Art != null) { art.Background = new ImageBrush(Widgets.Art) { Stretch = Stretch.UniformToFill }; art.Child = null; }
            else { art.Background = null; art.Child = tile; tile.InvalidateVisual(); }
            title.Text = Widgets.HasMedia ? Widgets.Title : Loc.T("Nothing playing");
            artist.Text = Widgets.HasMedia ? Widgets.Artist ?? "" : Loc.T("Play something in any app that supports media controls.");
            artist.TextWrapping = Widgets.HasMedia ? TextWrapping.NoWrap : TextWrapping.Wrap;
            artist.TextAlignment = TextAlignment.Center;
            source.Text = Widgets.HasMedia && Widgets.Source != null ? Widgets.Source.Split('!')[0].Split('_')[0] : "";
            ((TextBlock)play.Content).Text = Widgets.Playing ? "" : "";
        });
    }
}
