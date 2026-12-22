// A local Launchpad-style menu. Windows still handles the Win key and its shortcuts.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

internal sealed class LaunchEntry
{
    internal readonly string Name, Target;
    internal LaunchEntry(string name, string target) { Name = name; Target = target; }
}

internal static class LaunchCatalog
{
    internal static List<LaunchEntry> Read()
    {
        var all = new List<LaunchEntry>();
        foreach (var special in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            Scan(Environment.GetFolderPath(special), all);
        ReadAppsFolder(all);
        return Unique(all);
    }

    static void Scan(string root, List<LaunchEntry> all)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        var pending = new Queue<string>();
        pending.Enqueue(root);
        int visited = 0;
        while (pending.Count != 0 && visited++ < 200 && all.Count < 1000)
        {
            var dir = pending.Dequeue();
            try
            {
                foreach (var p in Directory.GetFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly).Take(1000 - all.Count))
                {
                    var name = Path.GetFileNameWithoutExtension(p);
                    if (!string.IsNullOrWhiteSpace(name)) all.Add(new LaunchEntry(name, p));
                }
                foreach (var p in Directory.GetDirectories(dir))
                    try { if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0) pending.Enqueue(p); }
                    catch (UnauthorizedAccessException) { } catch (IOException) { }
            }
            catch (UnauthorizedAccessException) { } catch (IOException) { }
        }
    }

    static object Member(object target, string member, BindingFlags flags, params object[] args)
    {
        return target == null ? null : target.GetType().InvokeMember(member, flags, null, target, args, CultureInfo.InvariantCulture);
    }
    static void Release(object o)
    {
        if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
    }
    static void ReadAppsFolder(List<LaunchEntry> all)
    {
        object shell = null, folder = null, items = null;
        try
        {
            var prog = Type.GetTypeFromProgID("Shell.Application");
            if (prog == null) return;
            shell = Activator.CreateInstance(prog);
            folder = Member(shell, "NameSpace", BindingFlags.InvokeMethod, "shell:AppsFolder");
            items = Member(folder, "Items", BindingFlags.InvokeMethod);
            if (items == null) return;
            int count = Math.Min(1000, Convert.ToInt32(Member(items, "Count", BindingFlags.GetProperty), CultureInfo.InvariantCulture));
            for (int i = 0; i < count; i++)
            {
                object entry = null;
                try
                {
                    entry = Member(items, "Item", BindingFlags.InvokeMethod, i);
                    var name = Member(entry, "Name", BindingFlags.GetProperty) as string;
                    var id = Member(entry, "Path", BindingFlags.GetProperty) as string;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
                    // AppsFolder supplies app IDs for Store apps. Desktop entries already have Start shortcuts.
                    if (id.IndexOf('!') > 0 && id.IndexOfAny(new[] { '\\', '/', ':', '\r', '\n', '"' }) < 0)
                        all.Add(new LaunchEntry(name, @"shell:AppsFolder\" + id));
                }
                catch (COMException) { } catch (TargetInvocationException) { } catch (MissingMemberException) { }
                finally { Release(entry); }
            }
        }
        catch (COMException) { } catch (TargetInvocationException) { } catch (MissingMemberException) { } catch (InvalidCastException) { }
        finally { Release(items); Release(folder); Release(shell); }
    }

    internal static List<LaunchEntry> Unique(IEnumerable<LaunchEntry> entries)
    {
        return entries.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Name) && !string.IsNullOrWhiteSpace(x.Target))
            .GroupBy(x => x.Name.Trim(), StringComparer.CurrentCultureIgnoreCase).Select(g => g.First())
            .OrderBy(x => x.Name, StringComparer.Create(Loc.Culture, true)).ToList();
    }
    internal static List<LaunchEntry> Find(IEnumerable<LaunchEntry> source, string query)
    {
        var tokens = (query ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var compare = Loc.Culture.CompareInfo;
        return source.Where(x => tokens.All(t => compare.IndexOf(x.Name, t, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)).ToList();
    }
}


// Place the visible card, not its transparent shadow margin, against the dock.
internal sealed class StartDockAnchor
{
    readonly N.RECT area, dock;
    readonly Edge edge;
    readonly double scale, wantedWidth, wantedHeight, dockGap;

    internal StartDockAnchor(N.RECT work, N.RECT shownDock, Edge orientation, double dpiScale, double width = 860, double height = 770, double gap = 4)
    { area = work; dock = shownDock; edge = orientation; scale = Math.Max(0.5, dpiScale);
      wantedWidth = width; wantedHeight = height; dockGap = gap; }

    internal N.RECT Bounds()
    {
        int pad = (int)Math.Round(12 * scale), gap = (int)Math.Round(dockGap * scale);
        int left = area.Left, right = area.Right, top = area.Top, bottom = area.Bottom;
        if (edge == Edge.Bottom) bottom = Math.Min(bottom, dock.Top - gap);
        if (edge == Edge.Top) top = Math.Max(top, dock.Bottom + gap);
        if (edge == Edge.Left) left = Math.Max(left, dock.Right + gap);
        if (edge == Edge.Right) right = Math.Min(right, dock.Left - gap);
        // Fallback if an unusual custom dock offset consumes the available area.
        if (right - left < 180 * scale) { left = area.Left; right = area.Right; }
        if (bottom - top < 210 * scale) { top = area.Top; bottom = area.Bottom; }
        int width = Math.Max(1, Math.Min((int)Math.Round(wantedWidth * scale) - 2 * pad, right - left));
        int height = Math.Max(1, Math.Min((int)Math.Round(wantedHeight * scale) - 2 * pad, bottom - top));
        int x = (dock.Left + dock.Right - width) / 2;
        int y = (dock.Top + dock.Bottom - height) / 2;
        if (edge == Edge.Bottom) y = bottom - height;
        if (edge == Edge.Top) y = top;
        if (edge == Edge.Left) x = left;
        if (edge == Edge.Right) x = right - width;
        x = Math.Max(left, Math.Min(right - width, x)); y = Math.Max(top, Math.Min(bottom - height, y));
        return new N.RECT { Left = x - pad, Top = y - pad, Right = x + width + pad, Bottom = y + height + pad };
    }

    internal void Place(Window window)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var r = Bounds();
        N.RECT existing;
        if (!N.GetWindowRect(hwnd, out existing) || !r.SameAs(existing))
            N.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, N.SWP_NOZORDER | N.SWP_NOACTIVATE);
    }

    internal double Scale { get { return scale; } }
    internal Edge Side { get { return edge; } }
}

internal sealed class LauncherWindow : Window
{
    readonly TextBox search;
    System.Windows.Threading.DispatcherTimer indexTimer;
    string indexTerm;
    bool indexBusy, indexReady, indexClosed;
    List<LaunchEntry> indexResults = new List<LaunchEntry>();
    readonly TextBlock status, placeholder;
    readonly ScrollViewer scroll;
    readonly Border listArea, listHeader;
    readonly StackPanel body;
    readonly Grid surface;
    readonly DockPanel chrome;
    Grid categoryLayer;
    Border categoryCard;
    Button categorySource;
    bool categoryClosing, closeAnimating, finishClose;
    readonly Edge menuEdge;
    List<LaunchEntry> apps, documents, searchable;
    HashSet<string> documentTargets;
    Dictionary<string, LaunchEntry> byTarget;
    readonly Action<string> launch;
    readonly bool real;
    readonly Settings profile;
    List<LaunchEntry> matches = new List<LaunchEntry>();

    bool showAll, showRecent, ready, busy;
    int popups;
    const int MaxResults = 150;

    static LaunchEntry Setting(string label, string uri) { return new LaunchEntry(Loc.T(label), uri); }
    static IEnumerable<LaunchEntry> KnownSettings()
    {
        yield return Setting("Windows settings", "ms-settings:");
        yield return Setting("Windows Update", "ms-settings:windowsupdate");
        yield return Setting("Power and sleep", "ms-settings:powersleep");
        yield return Setting("Accessibility", "ms-settings:easeofaccess");
        yield return Setting("Network and Internet", "ms-settings:network");
        yield return Setting("Date and time", "ms-settings:dateandtime");
        yield return Setting("Account settings", "ms-settings:yourinfo");
        yield return Setting("Display", "ms-settings:display");
        yield return Setting("Sound", "ms-settings:sound");
        yield return Setting("Wi-Fi Settings", "ms-settings:network-wifi");
        yield return Setting("Bluetooth Settings", "ms-settings:bluetooth");
        yield return Setting("Personalization", "ms-settings:personalization");
        yield return Setting("Installed apps", "ms-settings:appsfeatures");
    }

    internal LauncherWindow(IEnumerable<LaunchEntry> entries, Action<string> start, bool loadIcons, StartDockAnchor anchor = null)
    {
        launch = start;
        real = loadIcons;
        menuEdge = anchor == null ? Edge.Bottom : anchor.Side;
        profile = real ? App.S : new Settings();
        StartModel.Normalize(profile);
        SetCatalog(entries, real ? StartAssets.Documents : new List<LaunchEntry>());
        Title = Loc.T("Start menu");
        Width = Math.Min(profile.StartWidth, SystemParameters.WorkArea.Width - 30);
        Height = Math.Min(profile.StartHeight, SystemParameters.WorkArea.Height - 28);
        WindowStartupLocation = anchor == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        if (anchor != null)
        {
            var bounds = anchor.Bounds();
            Width = bounds.Width / anchor.Scale; Height = bounds.Height / anchor.Scale;
            SourceInitialized += (sender, e) => anchor.Place(this);
            DpiChanged += (sender, e) => Dispatcher.BeginInvoke(new Action(() => anchor.Place(this)));
        }
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent; AllowsTransparency = true; ShowInTaskbar = false; Topmost = true;
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "Text");
        chrome = new DockPanel { Margin = new Thickness(24, 18, 24, 14) };
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var close = IconButton(Loc.T("Close"), "close", Close, false);
        AutomationProperties.SetName(close, Loc.T("Close"));
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right); searchRow.Children.Add(close);
        var box = new Grid();
        search = new TextBox { MinHeight = 42, FontSize = 14, Padding = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var hint = Loc.T("Search apps, settings and documents");
        AutomationProperties.SetName(search, hint);
        search.SetResourceReference(FrameworkElement.StyleProperty, "StartSearch");
        box.Children.Add(search);
        box.Children.Add(new Border { Child = Symbol("search", 19), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsHitTestVisible = false });
        placeholder = new TextBlock { Text = hint, FontSize = 14, Margin = new Thickness(40, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Text3");
        box.Children.Add(placeholder); searchRow.Children.Add(box);
        search.LayoutUpdated += (sender, e) => AlignSearchHint();
        DockPanel.SetDock(searchRow, System.Windows.Controls.Dock.Top); chrome.Children.Add(searchRow);

        var footer = new DockPanel { Margin = new Thickness(0, 13, 0, 0) };
        var account = IconButton(Environment.UserName, "person", null, true);
        AutomationProperties.SetName(account, Loc.T("Account"));
        account.Click += (sender, e) => ProfileMenu(account);
        DockPanel.SetDock(account, System.Windows.Controls.Dock.Left); footer.Children.Add(account);
        var power = IconButton(Loc.T("Power"), "power", null, false);
        AutomationProperties.SetName(power, Loc.T("Power"));
        power.Click += (sender, e) => PowerMenu(power);
        DockPanel.SetDock(power, System.Windows.Controls.Dock.Right); footer.Children.Add(power);
        var prefs = IconButton(Loc.T("Start settings"), "settings", () => { Close(); App.OpenSettings("Start menu"); }, false);
        DockPanel.SetDock(prefs, System.Windows.Controls.Dock.Right); footer.Children.Add(prefs);
        status = new TextBlock { Margin = new Thickness(8, 0, 8, 0), FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        footer.Children.Add(status);
        var divider = new Border { Height = 1, Margin = new Thickness(2, 0, 2, 0) };
        divider.SetResourceReference(Border.BackgroundProperty, "Sep");
        var footerBox = new StackPanel { Children = { divider, footer } };
        DockPanel.SetDock(footerBox, System.Windows.Controls.Dock.Bottom); chrome.Children.Add(footerBox);

        body = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        listArea = new Border();
        listHeader = new Border();
        var content = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(listHeader, System.Windows.Controls.Dock.Top);
        content.Children.Add(listHeader);
        content.Children.Add(new Grid { Children = { scroll, listArea } });
        chrome.Children.Add(content);
        surface = new Grid { Margin = new Thickness(12) };
        var material = new GlassBackdrop { Look = () => profile, Radius = Math.Max(12, Math.Min(36, profile.CornerRadius)), OpacityOverride = profile.StartOpacity / 100, IsHitTestVisible = false };
        if (SystemParameters.HighContrast)
            surface.Children.Add(new Border { Background = SystemColors.WindowBrush, BorderBrush = SystemColors.WindowTextBrush,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(material.Radius) });
        else surface.Children.Add(material);
        surface.Children.Add(chrome);
        Content = surface;
        if (real)
        {
            indexTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
            indexTimer.Tick += (s, e) => { indexTimer.Stop(); SearchIndex(); };
            Closed += (s, e) => { indexClosed = true; indexTimer.Stop(); };
            StartAssets.Updated += UpdateCatalog;
            Closed += (s, e) => StartAssets.Updated -= UpdateCatalog;
        }
        search.TextChanged += (sender, e) => { placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Refresh(); };
        search.PreviewKeyDown += (sender, e) =>
        {
            if (e.Key == Key.Enter) { LaunchFirst(); e.Handled = true; }
            else if (e.Key == Key.Down) { var tile = FirstTile(); if (tile != null) tile.Focus(); e.Handled = true; }
        };
        PreviewKeyDown += (sender, e) =>
        {
            if (e.Key != Key.Escape || popups > 0) return;
            if (categoryLayer != null) CloseCategory();
            else if (!string.IsNullOrWhiteSpace(search.Text)) search.Clear();
            else if (showAll || showRecent) GoHome();
            else Close();
            e.Handled = true;
        };
        Loaded += (sender, e) => { if (anchor != null) anchor.Place(this); search.Focus(); Animate(surface, 220, anchor == null ? 13 : 4, true); };
        Activated += (sender, e) => { ready = true; };
        Closing += BeginClose;
        Deactivated += (sender, e) =>
        {
            if (!real || !ready || !profile.StartCloseOutside) return;
            Dispatcher.BeginInvoke(new Action(() => { if (!IsActive && IsVisible && popups == 0 && !busy) Close(); }));
        };
        Refresh();
    }

    void AlignSearchHint()
    {
        if (search.Text.Length != 0 || !search.IsLoaded || search.ActualWidth <= 0) return;
        Rect caret = search.GetRectFromCharacterIndex(0);
        if (caret.IsEmpty || placeholder.Parent == null) return;
        var start = search.TranslatePoint(caret.TopLeft, (UIElement)placeholder.Parent);
        if (Math.Abs(placeholder.Margin.Left - start.X) > .35)
            placeholder.Margin = new Thickness(start.X, 0, 18, 0);
    }

    internal double SearchAlignmentForTest()
    {
        var box = (UIElement)placeholder.Parent;
        var caret = search.GetRectFromCharacterIndex(0);
        if (caret.IsEmpty) return double.PositiveInfinity;
        return Math.Abs(search.TranslatePoint(caret.TopLeft, box).X - placeholder.TranslatePoint(new Point(0, 0), box).X);
    }

    void SetCatalog(IEnumerable<LaunchEntry> entries, List<LaunchEntry> recent)
    {
        var combined = entries.Concat(profile.StartCustomApps.Where(File.Exists).Select(path => new LaunchEntry(Path.GetFileNameWithoutExtension(path), path))).ToList();
        apps = LaunchCatalog.Unique(combined);
        documents = recent;
        documentTargets = new HashSet<string>(documents.Select(d => d.Target), StringComparer.OrdinalIgnoreCase);
        var settingsSearch = profile.StartSearchSettings ? KnownSettings() : Enumerable.Empty<LaunchEntry>();
        var fileSearch = profile.StartSearchDocuments ? documents : Enumerable.Empty<LaunchEntry>();
        searchable = LaunchCatalog.Unique(apps.Concat(settingsSearch).Concat(fileSearch));
        byTarget = searchable.Concat(documents).Concat(combined).GroupBy(x => x.Target, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    void UpdateCatalog()
    {
        SetCatalog(StartAssets.Apps, StartAssets.Documents);
        Refresh();
    }

    internal void SetQuery(string value) { search.Text = value; }
    internal int MatchCount { get { return matches.Count; } }
    internal bool LaunchFirst() { return matches.Count > 0 && Launch(matches[0]); }

    static Button Button(string label, Action action)
    {
        var button = new Button { Content = label, MinHeight = 30, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(3) };
        if (action != null) button.Click += (sender, e) => action();
        return button;
    }


    static UIElement Symbol(string name, double size, bool themeStroke = true)
    {
        string data;
        switch (name)
        {
            case "search": data = "M10,5 A5,5 0 1 0 10,15 A5,5 0 1 0 10,5 M14,14 L19,19"; break;
            case "close": data = "M6,6 L18,18 M18,6 L6,18"; break;
            case "person": data = "M12,3 A4,4 0 1 0 12,11 A4,4 0 1 0 12,3 M4,21 L4,19 Q4,14 12,14 Q20,14 20,19 L20,21"; break;
            case "add": data = "M12,4 V20 M4,12 H20"; break;
            case "hibernate": data = "M3,8 H21 V20 H3 Z M3,12 H21 M6,16 H11 M16,16 H17"; break;
            case "power": data = "M12,2 L12,11 M7,5 A8,8 0 1 0 17,5"; break;
            case "category": data = "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z"; break;
            case "document": data = "M6,3 H14 L19,8 V21 H6 Z M14,3 V8 H19 M9,13 H16 M9,17 H16"; break;
            case "settings": data = "M4,6 H20 M4,12 H20 M4,18 H20 M8,4 V8 M16,10 V14 M10,16 V20"; break;
            case "back": data = "M14,6 L8,12 L14,18"; break;
            case "lock": data = "M5,10 H19 V21 H5 Z M8,10 V7 A4,4 0 0 1 16,7 V10 M12,14 V17"; break;
            case "sleep": data = "M20,16 A9,9 0 0 1 8,4 A9,9 0 1 0 20,16"; break;
            case "restart": data = "M19,8 A8,8 0 1 0 20,15 M19,4 V9 H14"; break;
            case "switch": data = "M4,8 H20 L16,4 M20,16 H4 L8,20"; break;
            default: data = "M4,5 H20 V19 H4 Z M4,9 H20"; break;
        }
        var geometry = Geometry.Parse(data); geometry.Freeze();
        var path = new System.Windows.Shapes.Path { Data = geometry, StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        if (themeStroke) path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Text");
        else path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(MenuItem), 1) });
        return new Viewbox { Width = size, Height = size, IsHitTestVisible = false,
            Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
    }

    static Button IconButton(string label, string icon, Action action, bool showLabel)
    {
        var b = Button("", action);
        b.SetResourceReference(FrameworkElement.StyleProperty, "Bare");
        b.MinWidth = 36;
        var contents = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        contents.Children.Add(Symbol(icon, 18));
        if (showLabel) contents.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        b.Content = contents;
        b.ToolTip = label;
        AutomationProperties.SetName(b, label);
        return b;
    }

    void Animate(FrameworkElement element, int ms, double distance, bool scale)
    {
        if (!profile.Animations || !profile.StartMotion || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        ms = (int)Math.Max(80, Math.Min(360, ms * 100 / Math.Max(1, profile.Speed)));
        var transforms = new TransformGroup();
        var slide = new TranslateTransform(); var zoom = new ScaleTransform(1, 1);
        transforms.Children.Add(zoom); transforms.Children.Add(slide);
        element.RenderTransformOrigin = new Point(.5, .94);
        element.RenderTransform = transforms;
        Func<double, double, DoubleAnimation> animation = (from, to) => new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        element.BeginAnimation(UIElement.OpacityProperty, animation(scale ? 0 : .65, 1));
        slide.BeginAnimation(TranslateTransform.YProperty, animation(distance, 0));
        if (scale)
        {
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, animation(.98, 1));
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, animation(.98, 1));
        }
    }

    void BeginClose(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (finishClose || !IsLoaded || !IsVisible || App.IsQuitting || Dispatcher.HasShutdownStarted || !profile.StartCloseMotion || !CanAnimateStart()) return;
        e.Cancel = true;
        if (closeAnimating) return;
        closeAnimating = true;
        surface.IsHitTestVisible = false;
        var current = surface.RenderTransform as TransformGroup;
        var oldZoom = current == null ? null : current.Children.OfType<ScaleTransform>().FirstOrDefault();
        var oldSlide = current == null ? null : current.Children.OfType<TranslateTransform>().FirstOrDefault();
        var zoom = new ScaleTransform(oldZoom == null ? 1 : oldZoom.ScaleX, oldZoom == null ? 1 : oldZoom.ScaleY);
        var slide = new TranslateTransform(oldSlide == null ? 0 : oldSlide.X, oldSlide == null ? 0 : oldSlide.Y);
        var opacity = surface.Opacity;
        surface.RenderTransformOrigin = new Point(.5, .94);
        surface.RenderTransform = new TransformGroup { Children = { zoom, slide } };
        var duration = TimeSpan.FromMilliseconds(Math.Max(85, Math.Min(260, 160 * 100 / Math.Max(1, profile.Speed))));
        Func<double, double, DoubleAnimation> transition = (from, to) => new DoubleAnimation(from, to, duration)
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, transition(zoom.ScaleX, .967));
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, transition(zoom.ScaleY, .967));
        double x = menuEdge == Edge.Left ? -9 : menuEdge == Edge.Right ? 9 : 0;
        double y = menuEdge == Edge.Top ? -9 : menuEdge == Edge.Bottom ? 9 : 0;
        slide.BeginAnimation(TranslateTransform.XProperty, transition(slide.X, x));
        slide.BeginAnimation(TranslateTransform.YProperty, transition(slide.Y, y));
        var fade = transition(opacity, 0);
        fade.Completed += (source, args) =>
        {
            finishClose = true;
            Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) Close(); }));
        };
        surface.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    internal bool CloseAnimatesForTest { get { return closeAnimating; } }

    static Button FindButton(DependencyObject node)
    {
        var button = node as Button;
        if (button != null) return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var found = FindButton(VisualTreeHelper.GetChild(node, i));
            if (found != null) return found;
        }
        return null;
    }

    Button FirstTile()
    {
        if (listArea.Child != null) { listArea.UpdateLayout(); return FindButton(listArea.Child); }
        return body.Children.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Button>()).FirstOrDefault();
    }

    void GoHome()
    {
        showAll = false; showRecent = false; search.Clear(); Refresh();
        Animate(scroll, 165, 5, false);
        search.Focus();
    }

    void Heading(string label, params Button[] tools)
    {
        var row = new DockPanel { Margin = new Thickness(4, 11, 3, 4) };
        for (int i = tools.Length - 1; i >= 0; i--)
        {
            DockPanel.SetDock(tools[i], System.Windows.Controls.Dock.Right); row.Children.Add(tools[i]);
        }
        row.Children.Add(new TextBlock { Text = label, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(row);
    }

    void Note(string label)
    {
        var note = new TextBlock { Text = label, Margin = new Thickness(8, 8, 8, 8), TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        body.Children.Add(note);
    }

    IEnumerable<LaunchEntry> Resolve(IEnumerable<string> targets)
    {
        foreach (var key in targets)
        {
            LaunchEntry entry;
            if (byTarget.TryGetValue(key, out entry)) yield return entry;
        }
    }

    IEnumerable<LaunchEntry> Pins()
    {
        if (profile.StartPinsConfigured) return Resolve(profile.StartPins);
        if (real && StartAssets.PinsLoading) return Enumerable.Empty<LaunchEntry>();
        var sys = Resolve(StartAssets.WindowsPins).ToList();
        if (sys.Count > 0) return sys;
        // On Windows editions that don't export pins, use a small explicit set, never fill with arbitrary shortcuts.
        var names = new[] { "File Explorer", "Проводник", "Microsoft Edge", "Microsoft Store", "Settings", "Параметры",
            "Photos", "Фотографии", "Paint", "Calculator", "Калькулятор", "Notepad", "Блокнот", "Snipping Tool", "Ножницы" };
        return names.Select(n => apps.FirstOrDefault(a => string.Equals(a.Name, n, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a != null).Distinct().Take(12);
    }

    void AddCustom()
    {
        var chooser = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Add an app"), Filter =
            Loc.T("Applications and shortcuts") + "|*.exe;*.lnk", CheckFileExists = true, Multiselect = false };
        busy = true;
        try
        {
            if (chooser.ShowDialog(this) != true || !StartModel.IsCustomAppPath(chooser.FileName)) return;
            string path = chooser.FileName;
            EnsureUserPins();
            if (!byTarget.ContainsKey(path))
            {
                if (profile.StartCustomApps.Count >= 80) return;
                profile.StartCustomApps.Add(path);
                SetCatalog(real ? StartAssets.Apps : apps, documents);
            }
            if (!IsPinned(new LaunchEntry("", path))) { StartModel.TogglePin(profile, path); Changed(); }
        }
        finally { busy = false; }
    }

    const string PinDragFormat = "LiquidDock.Start.Pin";
    readonly string pinDragToken = Guid.NewGuid().ToString("N");

    void MakeDraggable(Button button, LaunchEntry entry)
    {
        Point start = new Point();
        bool armed = false;
        button.PreviewMouseLeftButtonDown += (s, e) => { start = e.GetPosition(button); armed = true; };
        button.PreviewMouseLeftButtonUp += (s, e) => armed = false;
        button.PreviewMouseMove += (s, e) =>
        {
            if (!armed || e.LeftButton != MouseButtonState.Pressed) return;
            Point now = e.GetPosition(button);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            armed = false;
            e.Handled = true;
            button.ReleaseMouseCapture();
            var data = new DataObject(PinDragFormat, pinDragToken + "|" + entry.Target);
            busy = true;
            try { DragDrop.DoDragDrop(button, data, DragDropEffects.Move); }
            finally { busy = false; }
        };
        button.AllowDrop = true;
        Func<DragEventArgs, string> source = e =>
        {
            string value = e.Data.GetDataPresent(PinDragFormat, false) ? e.Data.GetData(PinDragFormat, false) as string : null;
            if (value == null || !value.StartsWith(pinDragToken + "|", StringComparison.Ordinal)) return null;
            string target = value.Substring(pinDragToken.Length + 1);
            return !string.Equals(target, entry.Target, StringComparison.OrdinalIgnoreCase) &&
                Pins().Any(p => string.Equals(p.Target, target, StringComparison.OrdinalIgnoreCase)) ? target : null;
        };
        button.DragOver += (s, e) =>
        {
            bool valid = source(e) != null;
            e.Effects = valid ? DragDropEffects.Move : DragDropEffects.None;
            if (valid) button.Opacity = .63;
            e.Handled = true;
        };
        button.DragLeave += (s, e) => button.Opacity = 1;
        button.Drop += (s, e) =>
        {
            button.Opacity = 1;
            string moved = source(e);
            if (moved == null) return;
            bool after = e.GetPosition(button).X > button.ActualWidth / 2;
            EnsureUserPins();
            if (StartModel.MovePin(profile, moved, entry.Target, after))
                Dispatcher.BeginInvoke(new Action(Changed));
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
    }
    void EnsureUserPins()
    {
        if (profile.StartPinsConfigured) return;
        profile.StartPins = Pins().Select(a => a.Target).ToList();
        profile.StartPinsConfigured = true;
    }

    bool IsPinned(LaunchEntry entry)
    {
        return Pins().Any(e => string.Equals(e.Target, entry.Target, StringComparison.OrdinalIgnoreCase));
    }

    void Changed()
    {
        if (real) App.Changed();
        Refresh();
    }


    void QueueIndexSearch(bool needed)
    {
        if (indexTimer == null || indexClosed) return;
        string term = needed ? IndexedApps.Term(search.Text) : null;
        if (string.Equals(term, indexTerm, StringComparison.OrdinalIgnoreCase)) return;
        indexTerm = term;
        indexReady = false;
        indexResults.Clear();
        indexTimer.Stop();
        if (term != null) indexTimer.Start();
    }

    async void SearchIndex()
    {
        if (indexClosed || indexBusy || indexReady || indexTerm == null) return;
        string term = indexTerm;
        indexBusy = true;
        List<LaunchEntry> results;
        try { results = await System.Threading.Tasks.Task.Run(() => IndexedApps.Find(term)); }
        catch (Exception) { results = new List<LaunchEntry>(); }
        finally { indexBusy = false; }
        if (indexClosed) return;
        if (!string.Equals(term, indexTerm, StringComparison.OrdinalIgnoreCase))
        {
            if (indexTerm != null && !indexTimer.IsEnabled) indexTimer.Start();
            return;
        }
        indexReady = true;
        indexResults = results;
        Refresh();
    }

    void Refresh()
    {
        body.Children.Clear();
        listArea.Child = null;
        bool querying = !string.IsNullOrWhiteSpace(search.Text);
        matches = LaunchCatalog.Find(querying ? searchable : apps, search.Text);
        QueueIndexSearch(querying && matches.Count == 0);
        if (querying && matches.Count == 0 && indexReady) matches = indexResults;
        status.Text = "";
        bool listing = false;
        if (querying)
        {
            Heading(Loc.T("Search results"), Button(Loc.T("Search files in Windows"), SearchWindows));
            if (matches.Count == 0) Note(Loc.T(indexTerm != null && !indexReady ? "Searching for applications…" : "Nothing matches your search."));
            else { SetList(matches); listing = true; }
        }
        else if (showRecent || showAll)
        {
            string title = Loc.T(showRecent ? "Recent" : "All applications");
            matches = showRecent ? Recents() : apps;
            if (showRecent) Heading(title, IconButton(Loc.T("Back"), "back", GoHome, true),
                Button(Loc.T("Recent files"), () => ShellUri("shell:Recent")));
            else Heading(title, IconButton(Loc.T("Back"), "back", GoHome, true));
            if (matches.Count > 0) { SetList(matches); listing = true; }
            else Note(Loc.T(showRecent ? "Apps and recent files will appear here." : "No applications to show."));
        }
        else
        {
            var all = Button(Loc.T("All applications"), () => { showAll = true; Refresh(); Animate(listArea, 165, 5, false); });
            if (profile.StartShowPinned)
            {
                Heading(Loc.T("Pinned"), all, IconButton(Loc.T("Add an app"), "add", AddCustom, false));
                var pins = Pins().ToList();
                if (pins.Count > 0) AddApps(pins, false, true);
                else Note(Loc.T(real && (StartAssets.Loading || StartAssets.PinsLoading) ? "Loading applications…" : "Pin an app from its context menu."));
            }
            else Heading(Loc.T("Applications"), all);
            if (profile.StartShowRecent)
            {
                Heading(Loc.T("Recent"), Button(Loc.T("Show all"), () => { showRecent = true; Refresh(); Animate(listArea, 165, 5, false); }));
                var recent = Recents().Take(6).ToList();
                if (recent.Count == 0) Note(Loc.T("Apps and recent files will appear here."));
                else AddApps(recent, true);
            }
            if (profile.StartShowCategories)
            {
                Heading(Loc.T("Categories"));
                var categories = new CategoryGrid(profile.StartCategoryGap);
                var byCategory = apps.ToLookup(StartModel.Category);
                foreach (var name in StartModel.Categories)
                    if (byCategory.Contains(name)) categories.Children.Add(CollectionTile(Loc.T(name), byCategory[name]));
                foreach (var group in profile.StartFolders)
                    categories.Children.Add(CollectionTile(group.Name, Resolve(group.Targets)));
                body.Children.Add(categories);
            }
        }
        var selectedHeader = listing ? body.Children.OfType<FrameworkElement>().FirstOrDefault() : null;
        if (selectedHeader != null)
        {
            body.Children.Remove(selectedHeader);
            listHeader.Child = selectedHeader;
        }
        else listHeader.Child = null;
        scroll.Visibility = listing ? Visibility.Collapsed : Visibility.Visible;
        listArea.Visibility = listing ? Visibility.Visible : Visibility.Collapsed;
        scroll.ScrollToTop();
    }

    sealed class StartRow
    {
        public LauncherWindow Owner;
        public LaunchEntry First, Second;
    }

    public sealed class VirtualRow : Grid
    {
        public VirtualRow()
        {
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition());
            DataContextChanged += (s, e) =>
            {
                Children.Clear();
                var row = e.NewValue as StartRow;
                if (row == null) return;
                var first = row.Owner.AppTile(row.First, true);
                SetColumn(first, 0); Children.Add(first);
                if (row.Second != null)
                {
                    var second = row.Owner.AppTile(row.Second, true);
                    SetColumn(second, 1); Children.Add(second);
                }
            };
        }
    }

    void SetList(List<LaunchEntry> entries) { listArea.Child = MakeList(entries); }

    ListBox MakeList(List<LaunchEntry> entries)
    {
        var rows = new List<StartRow>((entries.Count + 1) / 2);
        for (int i = 0; i < entries.Count; i += 2)
            rows.Add(new StartRow { Owner = this, First = entries[i], Second = i + 1 < entries.Count ? entries[i + 1] : null });
        var items = new ListBox { ItemsSource = rows, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0), ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(VirtualRow)) } };
        ScrollViewer.SetCanContentScroll(items, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(items, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(items, true);
        VirtualizingPanel.SetVirtualizationMode(items, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(items, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(items, new VirtualizationCacheLength(.35));
        VirtualizingPanel.SetCacheLengthUnit(items, VirtualizationCacheLengthUnit.Page);
        items.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        var style = new Style(typeof(ListBoxItem));
        var factory = new FrameworkElementFactory(typeof(ContentPresenter));
        factory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = factory }));
        style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        items.ItemContainerStyle = style;
        return items;
    }

    internal void ShowAllForTest() { showAll = true; Refresh(); }
    internal int RealizedRowsForTest()
    {
        var list = listArea.Child as ListBox;
        return list == null ? 0 : Enumerable.Range(0, list.Items.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
    }

    internal bool HasLastAppForTest()
    {
        var list = listArea.Child as ListBox;
        if (list == null || list.Items.Count == 0) return false;
        list.ScrollIntoView(list.Items[list.Items.Count - 1]);
        list.UpdateLayout();
        return list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1) != null;
    }
    List<LaunchEntry> Recents()
    {
        return Resolve(profile.StartRecent).Concat(documents)
            .GroupBy(x => x.Target, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }


    UIElement Glyph(LaunchEntry entry, int size)
    {
        bool settings = entry.Target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase);
        bool document = documentTargets.Contains(entry.Target);
        var grid = new Grid { Width = size, Height = size };
        var backing = new Border { CornerRadius = new CornerRadius(Math.Max(4, size * .22)) };
        backing.SetResourceReference(Border.BackgroundProperty, "Field");
        grid.Children.Add(backing);
        grid.Children.Add(Symbol(settings ? "settings" : document ? "document" : "app", size * .68));
        if (real && !settings && !document)
        {
            var image = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
            image.Loaded += (s, e) => StartAssets.Bind(image, entry.Target);
            grid.Children.Add(image);
        }
        return grid;
    }

    // A fixed-cell responsive grid, centered independently on every row.
    internal sealed class CategoryGrid : Panel
    {
        internal const double TileWidth = 151, TileHeight = 132;
        readonly double CellWidth, CellHeight;
        internal CategoryGrid(double gap = 16) { CellWidth = TileWidth + gap; CellHeight = TileHeight + gap; }

        int Columns(double width)
        {
            return double.IsInfinity(width) ? Math.Max(1, InternalChildren.Count) :
                Math.Max(1, (int)Math.Floor(width / CellWidth));
        }

        protected override Size MeasureOverride(Size available)
        {
            int columns = Columns(available.Width);
            double width = double.IsInfinity(available.Width) ? CellWidth : Math.Min(CellWidth, available.Width);
            foreach (UIElement child in InternalChildren) child.Measure(new Size(width, CellHeight));
            int count = InternalChildren.Count;
            return new Size(Math.Min(count, columns) * width, ((count + columns - 1) / columns) * CellHeight);
        }

        protected override Size ArrangeOverride(Size available)
        {
            int columns = Columns(available.Width);
            double width = Math.Min(CellWidth, available.Width);
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                int row = i / columns;
                int count = Math.Min(columns, InternalChildren.Count - row * columns);
                double left = (available.Width - count * width) / 2;
                InternalChildren[i].Arrange(new Rect(left + (i % columns) * width, row * CellHeight, width, CellHeight));
            }
            return available;
        }
    }


    void OpenCategory(string title, IEnumerable<LaunchEntry> entries, Button source)
    {
        if (categoryLayer != null) return;
        var content = entries.ToList();
        categorySource = source;
        categoryLayer = new Grid { ClipToBounds = true };
        var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(118, 0, 0, 0)) };
        veil.MouseLeftButtonDown += (s, e) => { e.Handled = true; CloseCategory(); };
        categoryLayer.Children.Add(veil);

        var layout = new DockPanel { Margin = new Thickness(17, 13, 17, 12) };
        var header = new DockPanel { Margin = new Thickness(1, 0, 1, 8) };
        var close = IconButton(Loc.T("Close category"), "close", CloseCategory, false);
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right); header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top); layout.Children.Add(header);
        if (content.Count != 0) layout.Children.Add(MakeList(content));
        else layout.Children.Add(new TextBlock { Text = Loc.T("No applications to show."), Margin = new Thickness(6) });

        var frame = new Grid { Children = { new GlassBackdrop { Look = () => profile,
            Radius = Math.Max(12, Math.Min(32, profile.CornerRadius)), MinTint = .98, IsHitTestVisible = false }, layout } };
        categoryCard = new Border { Child = frame, Background = Brushes.Transparent,
            Width = Math.Max(80, Math.Min(600, surface.ActualWidth - 48)),
            Height = Math.Max(80, Math.Min(surface.ActualHeight - 42, Math.Max(224, 76 + ((content.Count + 1) / 2) * 48))),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(.5, .5) };
        AutomationProperties.SetName(categoryCard, title);
        AutomationProperties.SetAutomationId(categoryCard, "StartCategoryDialog");
        KeyboardNavigation.SetTabNavigation(categoryCard, KeyboardNavigationMode.Cycle);
        categoryLayer.Children.Add(categoryCard);
        chrome.IsEnabled = false;
        surface.Children.Add(categoryLayer);
        categoryLayer.UpdateLayout();
        close.Focus();
        AnimateCategory(true, null);
    }

    bool CanAnimateStart()
    { return profile.Animations && profile.StartMotion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast; }

    void AnimateCategory(bool opening, Action finished)
    {
        if (!profile.StartCategoryMotion || !CanAnimateStart() || categoryCard == null || categorySource == null ||
            categoryCard.ActualWidth <= 0 || categoryCard.ActualHeight <= 0 ||
            !surface.IsAncestorOf(categorySource))
        { if (finished != null) finished(); return; }
        var popup = categoryCard;
        var origin = categorySource.TranslatePoint(new Point(categorySource.ActualWidth / 2, categorySource.ActualHeight / 2), surface);
        var middle = popup.TranslatePoint(new Point(popup.ActualWidth / 2, popup.ActualHeight / 2), surface);
        double dx = origin.X - middle.X, dy = origin.Y - middle.Y;
        double sx = Math.Max(.18, Math.Min(1, categorySource.ActualWidth / popup.ActualWidth));
        double sy = Math.Max(.18, Math.Min(1, categorySource.ActualHeight / popup.ActualHeight));
        var zoom = new ScaleTransform(); var slide = new TranslateTransform();
        popup.RenderTransform = new TransformGroup { Children = { zoom, slide } };
        double ms = Math.Max(90, Math.Min(350, (opening ? 240 : 155) * 100 / Math.Max(1, profile.Speed)));
        Func<double, double, DoubleAnimation> make = (small, big) => new DoubleAnimation(opening ? small : big, opening ? big : small,
            TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn } };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, make(sx, 1));
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, make(sy, 1));
        slide.BeginAnimation(TranslateTransform.XProperty, make(dx, 0));
        slide.BeginAnimation(TranslateTransform.YProperty, make(dy, 0));
        var fade = make(0, 1);
        if (finished != null) fade.Completed += (s, e) => finished();
        popup.BeginAnimation(OpacityProperty, fade);
    }

    void CloseCategory()
    {
        if (categoryLayer == null || categoryClosing) return;
        categoryClosing = true;
        categoryCard.IsHitTestVisible = false;
        AnimateCategory(false, () =>
        {
            surface.Children.Remove(categoryLayer);
            chrome.IsEnabled = true;
            var from = categorySource;
            categoryLayer = null; categoryCard = null; categorySource = null; categoryClosing = false;
            if (from == null || !surface.IsAncestorOf(from) || !from.Focus()) search.Focus();
        });
    }

    internal bool CategoryModalOpenForTest { get { return categoryLayer != null; } }
    internal void CloseCategoryForTest() { CloseCategory(); }

    Button CollectionTile(string title, IEnumerable<LaunchEntry> entries)
    {
        var tile = Button("", null);
        var snapshot = entries.ToList();
        tile.Click += (s, e) => OpenCategory(title, snapshot, tile);
        tile.Width = CategoryGrid.TileWidth; tile.Height = CategoryGrid.TileHeight; tile.Margin = new Thickness(profile.StartCategoryGap / 2);
        tile.SetResourceReference(FrameworkElement.StyleProperty, "StartCategory");
        var content = new StackPanel();
        var icons = new WrapPanel { Width = 76, MinHeight = 70, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 7), ItemWidth = 38, ItemHeight = 35 };
        foreach (var entry in snapshot.Take(4))
            icons.Children.Add(new Border { Child = Glyph(entry, 27), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (icons.Children.Count == 0)
            icons.Children.Add(Symbol("category", 27));
        content.Children.Add(icons);
        content.Children.Add(new TextBlock { Text = title, Width = 132, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.WrapWithOverflow, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 37 });
        tile.Content = content;
        tile.ToolTip = title;
        AutomationProperties.SetName(tile, title);
        return tile;
    }

    Button AppTile(LaunchEntry entry, bool compact)
    {
        var b = Button("", () => Launch(entry));
        b.ToolTip = entry.Name;
        b.HorizontalContentAlignment = compact ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        b.SetResourceReference(FrameworkElement.StyleProperty, compact ? "Row" : "Bare");
        AutomationProperties.SetName(b, entry.Name);
        var line = new DockPanel { LastChildFill = true };
        var icon = new Border { Child = Glyph(entry, compact ? 25 : 34), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = compact ? new Thickness(0, 0, 9, 0) : new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(icon, compact ? System.Windows.Controls.Dock.Left : System.Windows.Controls.Dock.Top);
        line.Children.Add(icon);
        line.Children.Add(new TextBlock { Text = entry.Name, Width = compact ? double.NaN : 77,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = compact ? TextAlignment.Left : TextAlignment.Center,
            FontSize = compact ? 13 : 12, TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 32 });
        b.Content = line;
        if (!documentTargets.Contains(entry.Target) && !entry.Target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            b.ContextMenu = Menu();
            b.ContextMenu.Opened += (sender, e) =>
            {
                b.ContextMenu.Items.Clear();
                AddEntry(b.ContextMenu, IsPinned(entry) ? "Unpin from Start" : "Pin to Start", () =>
                {
                    EnsureUserPins(); StartModel.TogglePin(profile, entry.Target); Changed();
                });
            };
            b.ContextMenu.Items.Add(new MenuItem { Header = Loc.T("Pin to Start") });
        }
        return b;
    }

    void AddApps(IEnumerable<LaunchEntry> entries, bool compact, bool pinned = false)
    {
        var panel = new WrapPanel { ItemWidth = compact ? 185 : 98, ItemHeight = compact ? 47 : 81 };
        KeyboardNavigation.SetDirectionalNavigation(panel, KeyboardNavigationMode.Cycle);
        foreach (var entry in entries)
        {
            var tile = AppTile(entry, compact);
            if (pinned) MakeDraggable(tile, entry);
            panel.Children.Add(tile);
        }
        body.Children.Add(panel);
    }
    ContextMenu Menu()
    {
        var menu = new ContextMenu();
        menu.Opened += (sender, e) => popups++;
        menu.Closed += (sender, e) => { if (popups > 0) popups--; };
        return menu;
    }

    static void AddEntry(ItemsControl parent, string label, Action action, string icon = null)
    {
        var item = new MenuItem { Header = Loc.T(label) };
        if (icon != null) item.Icon = Symbol(icon, 16, false);
        item.Click += (sender, e) => action();
        parent.Items.Add(item);
    }

     bool Confirm(string message)
    {
        busy = true;
        try { return MessageBox.Show(this, Loc.T(message), Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes; }
        finally { busy = false; }
    }

     void ProfileMenu(Button button)
    {
        var menu = Menu();
        AddEntry(menu, "Account settings", () => RunAction("account", null), "person");
        AddEntry(menu, "Switch user", () => RunAction("switch", "Open the Windows sign-in screen to choose another user?"), "switch");
        AddEntry(menu, "Lock", () => RunAction("lock", null), "lock");
        AddEntry(menu, "Sign out", () => RunAction("signout", "Sign out now? Save all open documents first."), "switch");
        OpenMenu(button, menu);
    }

    void PowerMenu(Button button) { OpenMenu(button, CreatePowerMenu(StartActions.CanHibernate())); }

    internal ContextMenu CreatePowerMenu(bool hibernate)
    {
        var menu = Menu();
        AddEntry(menu, "Lock", () => RunAction("lock", null), "lock");
        menu.Items.Add(new Separator());
        AddEntry(menu, "Sleep", () => RunAction("sleep", "Put the computer to sleep now?"), "sleep");
        if (hibernate) AddEntry(menu, "Hibernate", () => RunAction("hibernate", "Put the computer into hibernation now?"), "hibernate");
        AddEntry(menu, "Restart", () => RunAction("restart", "Restart now? Save all open documents first."), "restart");
        AddEntry(menu, "Shut down", () => RunAction("shutdown", "Shut down now? Save all open documents first."), "power");
        return menu;
    }

    static void OpenMenu(Button button, ContextMenu menu)
    {
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    void RunAction(string id, string confirmation)
    {
        if (confirmation != null && !Confirm(confirmation)) return;
        busy = true;
        try
        {
            if (!StartActions.Invoke(id, confirmation != null)) { status.Text = Loc.T("Windows did not complete that action."); return; }
            if (IsVisible) Close();
        }
        catch (Exception) { status.Text = Loc.T("Windows did not complete that action."); }
        finally { busy = false; }
    }

    void SearchWindows()
    {
        if (string.IsNullOrWhiteSpace(search.Text)) return;
        ShellUri("search-ms:query=" + Uri.EscapeDataString(search.Text.Trim()));
    }

    void ShellUri(string target)
    {
        if (Launch(new LaunchEntry(Loc.T("Windows"), target))) return;
    }

    bool Launch(LaunchEntry entry)
    {
        busy = true;
        try
        {
            launch(entry.Target);
            if (real && byTarget.ContainsKey(entry.Target)) { StartModel.Record(profile, entry.Target); App.Changed(); }
            if (IsVisible) Close();
            return true;
        }
        catch (Exception) { status.Text = Loc.F("Couldn't open “{0}”.", entry.Name); return false; }
        finally { busy = false; }
    }
}
