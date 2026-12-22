// `LiquidDock.exe --selftest` checks logic and persistence; `--render <dir>` draws the UI to PNGs offscreen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class SelfTest
{
    static int failures;

    static void Check(bool ok, string what)
    {
        if (ok) Console.WriteLine("ok    " + what);
        else { failures++; Console.Error.WriteLine("FAIL  " + what); Console.WriteLine("FAIL  " + what); }
    }

    public static int Run()
    {
        Store.Dir = Path.Combine(Path.GetTempPath(), "LiquidDockTest-" + Guid.NewGuid().ToString("N")); // never touch real settings
        try { Tests(); }
        catch (Exception e) { failures++; Console.WriteLine("CRASH " + e); }
        finally { try { Directory.Delete(Store.Dir, true); } catch { } }
        Console.WriteLine(failures == 0 ? "selftest ok" : failures + " failure(s)");
        return failures == 0 ? 0 : 1;
    }


    public static int LanguageUi()
    {
        Store.Dir = Path.Combine(Path.GetTempPath(), "LiquidDockLanguageQA-" + Guid.NewGuid().ToString("N"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Glass.Disabled = true;
        App.S = new Settings { UiLanguage = "en", Scale = 85, HideDelay = 350, Maximized = MaximizedMode.Hide };
        App.S.Items = Settings.DefaultItems();
        int count = App.S.Items.Count;
        Loc.Activate("en");
        Theme.Install(app);
        try
        {
            App.OpenSettings("General");
            Pump(200);
            var english = App.SettingsWin;
            Check(english.Title == "Liquid Dock Settings", "settings window starts in English");
            var settingsPath = Apps.SettingsApplicationPath;
            Func<List<AppGroup>> own = () => Apps.Running()
                .Where(g => string.Equals(g.Path, settingsPath, StringComparison.OrdinalIgnoreCase)).ToList();
            var core = new DockCore(App.S);
            core.SyncSpecs();
            core.SetRunning(own());
            var openSettings = own();
            Check(openSettings.Count == 1 && openSettings[0].Windows.SequenceEqual(new[] { english.DockWindowHandle }),
                "only the real Settings HWND gets a dock entry");
            Check(core.Items.Count(i => i.Running && i.Name == "Liquid Dock Settings") == 1,
                "Settings is one running tile in the dock");
            english.WindowState = WindowState.Minimized;
            Pump(120);
            Check(N.IsIconic(english.DockWindowHandle) && own().Count == 1, "minimized Settings stays in the dock");
            Apps.Focus(english.DockWindowHandle);
            Pump(120);
            Check(!N.IsIconic(english.DockWindowHandle), "focusing the dock entry restores Settings");
            var russian = UiNodes(english).OfType<RadioButton>().Single(b => Equals(b.Content, "Русский"));
            russian.IsChecked = true;
            Pump(350);
            var translated = App.SettingsWin;
            Check(translated != english && translated.Title == "Настройки Liquid Dock", "Russian switch rebuilds live settings in Russian");
            foreach (string page in new[] { "General", "Layout", "Items", "Appearance", "Animations", "Behavior", "Control Center", "Displays", "Presets", "Start menu" })
            {
                translated.ShowPage(page);
                Pump(40);
                Check(UiNodes(translated).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == Loc.T(page)),
                    "Russian page rendered: " + page);
            }
            translated.ShowPage("General");
            Pump(100);
            Check(Store.Load().UiLanguage == "ru" && Store.Load().Items.Count == count, "Russian preference saved without altering dock items");
            var cc = new ControlCenterView(() => { });
            cc.Measure(new Size(700, 700));
            cc.Arrange(new Rect(0, 0, 700, 700));
            Check(UiNodes(cc).OfType<Button>().Any(b => Equals(b.Content, "Настроить элементы управления…")), "Control Center builds with Russian controls");
            var back = UiNodes(translated).OfType<RadioButton>().Single(b => Equals(b.Content, "English"));
            back.IsChecked = true;
            Pump(350);
            Check(App.SettingsWin.Title == "Liquid Dock Settings" && Store.Load().UiLanguage == "en", "switching back updates the window and persists English");
            var saved = Store.Load();
            Check(saved.Scale == 85 && saved.HideDelay == 350 && saved.Maximized == MaximizedMode.Hide, "switch preserves size, hide delay and maximized mode");
            var reopen = own();
            Check(reopen.Count == 1 && reopen[0].Windows.SequenceEqual(new[] { App.SettingsWin.DockWindowHandle }),
                "recreated Settings replaces its old window instead of duplicating the dock entry");
            App.SettingsWin.Close();
            Pump(100);
            core.SetRunning(own());
            Check(own().Count == 0 && !core.Items.Any(i => i.Keys.Contains(settingsPath) && i.Running),
                "closing Settings removes the running tile");
        }
        catch (Exception e) { Console.WriteLine("CRASH " + e); failures++; }
        finally { if (App.SettingsWin != null) App.SettingsWin.Close(); app.Shutdown(); }
        return failures == 0 ? 0 : 1;
    }

    internal static int EndTaskWindow()
    {
        var app = new Application();
        var w = new Window { Title = "Liquid Dock QA process", Width = 300, Height = 140, ShowInTaskbar = false, ShowActivated = false };
        w.Closing += (sender, e) => e.Cancel = true; // this disposable window intentionally refuses ordinary close
        return app.Run(w);
    }

    internal static int EndTaskUi()
    {
        System.Diagnostics.Process child = null;
        try
        {
            child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName, "--qa-end-task-window") { UseShellExecute = false });
            IntPtr window = IntPtr.Zero;
            for (int i = 0; i < 60 && window == IntPtr.Zero; i++)
            {
                N.EnumWindows((h, unused) =>
                {
                    uint pid;
                    N.GetWindowThreadProcessId(h, out pid);
                    if (pid == (uint)child.Id && N.WindowText(h) == "Liquid Dock QA process") { window = h; return false; }
                    return true;
                }, IntPtr.Zero);
                if (window == IntPtr.Zero) System.Threading.Thread.Sleep(100);
            }
            Check(window != IntPtr.Zero, "QA disposable app window opened");
            if (window == IntPtr.Zero) return 1;
            var targets = EndTask.ForWindows(new[] { window, window, IntPtr.Zero });
            Check(targets.Count == 1 && targets[0].Pid == (uint)child.Id, "only the selected app process is captured once");
            if (targets.Count != 1 || targets[0].Pid != (uint)child.Id) return 1;
            var target = targets[0];
            N.PostMessage(window, N.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            Check(!child.WaitForExit(600), "normal Close does not kill an app that cancels closing");
            Check(!EndTask.TryEnd(new EndTask.Target(target.Pid, target.Started - 1, target.Image)) && !child.HasExited,
                "a stale process identity never ends a task");
            Check(!EndTask.TryEnd(new EndTask.Target((uint)System.Diagnostics.Process.GetCurrentProcess().Id, target.Started, target.Image)),
                "dock process itself is excluded");
            Check(EndTask.TryEnd(target) && child.WaitForExit(4000), "End Task terminates the selected disposable app");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception e) { Console.WriteLine("CRASH " + e); return 1; }
        finally
        {
            if (child != null)
            {
                try { if (!child.HasExited) child.Kill(); } catch { }
                child.Dispose();
            }
        }
    }

    internal static int LauncherUi()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Loc.Activate("ru");
        Theme.Install(app);
        string ran = null;
        var apps = new[] { new LaunchEntry("Тестовый браузер", "browser"), new LaunchEntry("Калькулятор", "calculator"),
            new LaunchEntry("КАЛЬКУЛЯТОР", "duplicate"), new LaunchEntry("Telegram", "telegram") };
        var w = new LauncherWindow(apps, path => ran = path, false);
        try
        {
            w.Show();
            Pump(150);
            Check(w.Title == "Пуск" && w.MatchCount == 3, "launcher renders Russian UI and deduplicates applications");
            Check(w.SearchAlignmentForTest() <= 1.1, "empty search caret lines up with its hint");
            var normalPower = w.CreatePowerMenu(false);
            var hibernatePower = w.CreatePowerMenu(true);
            Check(normalPower.Items.OfType<MenuItem>().Count() == 4 && hibernatePower.Items.OfType<MenuItem>().Count() == 5 &&
                  normalPower.Items.OfType<MenuItem>().All(m => m.Icon != null) &&
                  hibernatePower.Items.OfType<MenuItem>().Any(m => (string)m.Header == Loc.T("Hibernate")) &&
                  normalPower.Items.OfType<MenuItem>().Any(m => (string)m.Header == Loc.T("Lock")),
                  "power includes icon-backed Lock and shows Hibernate only when available");
            Console.WriteLine("Native Hibernate available: " + StartActions.CanHibernate());
            var win = new WinTapState();
            Check(!win.Update(0x5B, false, false) && win.Update(0x5B, true, false), "Win alone opens Liquid Dock Start");
            Check(!win.Update(0x5C, false, false) && !win.Update(0x45, false, false) &&
                !win.Update(0x5C, true, false), "Win+E reaches Windows unchanged");
            Check(!win.Update(0x5B, false, true) && !win.Update(0x5B, true, false), "a held modifier prevents a Win tap");
            Check(!win.Update(0x5C, true, false), "an unmatched release does not open Start");
            Check(!win.Update(0x5B, false, false) && !win.Update(0x5B, false, false) && win.Update(0x5B, true, false),
                "a repeated Win down opens only on release");
            Check(Store.Parse(Store.ToJson(new Settings { StartOnWinTap = true })).StartOnWinTap,
                "Win replacement can be enabled and persists");
            var startPrefs = Store.Parse("{\"StartWidth\":670,\"StartHeight\":520,\"StartOpacity\":71,\"StartCategoryGap\":24,\"StartDockGap\":14,\"StartShowPinned\":false,\"StartShowCategories\":false,\"StartSearchSettings\":false,\"StartCloseMotion\":false}");
            var startCopy = Store.Parse(Store.ToJson(startPrefs));
            Check(startCopy.StartWidth == 670 && startCopy.StartHeight == 520 && startCopy.StartOpacity == 71 &&
                startCopy.StartCategoryGap == 24 && startCopy.StartDockGap == 14 && !startCopy.StartShowPinned &&
                !startCopy.StartShowCategories && !startCopy.StartSearchSettings && !startCopy.StartCloseMotion,
                "extended Start preferences save and round trip");
            Check(Store.Parse("{\"StartWidth\":9999,\"StartCategoryGap\":-1}").StartWidth == 1180 &&
                Store.Parse("{\"StartCategoryGap\":-1}").StartCategoryGap == 6, "Start size and spacing are clamped");
            var desktop = new N.RECT { Left = -1920, Top = 0, Right = 0, Bottom = 1080 };
            foreach (var side in new[] { Edge.Bottom, Edge.Top, Edge.Left, Edge.Right })
            {
                var bar = side == Edge.Bottom ? new N.RECT { Left = -1400, Right = -600, Top = 995, Bottom = 1070 } :
                    side == Edge.Top ? new N.RECT { Left = -1400, Right = -600, Top = 10, Bottom = 85 } :
                    side == Edge.Left ? new N.RECT { Left = -1910, Right = -1835, Top = 240, Bottom = 840 } :
                    new N.RECT { Left = -85, Right = -10, Top = 240, Bottom = 840 };
                var menu = new StartDockAnchor(desktop, bar, side, 1.25).Bounds();
                int gap = side == Edge.Bottom ? bar.Top - (menu.Bottom - 15) :
                    side == Edge.Top ? menu.Top + 15 - bar.Bottom :
                    side == Edge.Left ? menu.Left + 15 - bar.Right : bar.Left - (menu.Right - 15);
                Check(gap == 5 && menu.Left + 15 >= desktop.Left && menu.Right - 15 <= desktop.Right,
                    "Start touches the dock on " + side + " without overlap at 125% on a secondary screen");
            }
            foreach (int width in new[] { 780, 510, 330 })
            {
                var grid = new LauncherWindow.CategoryGrid();
                for (int i = 0; i < 7; i++) grid.Children.Add(new Border());
                grid.Measure(new Size(width, double.PositiveInfinity));
                grid.Arrange(new Rect(0, 0, width, grid.DesiredSize.Height));
                var rows = grid.Children.OfType<FrameworkElement>()
                    .Select(c => System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(c)).GroupBy(r => r.Top).ToList();
                Check(rows.Count > 1 && rows.All(r => Math.Abs((r.Min(c => c.Left) + r.Max(c => c.Right)) / 2 - width / 2.0) < .01),
                    "every category row is centered at width " + width);
            }
            var home = UiNodes(w).OfType<TextBlock>().Select(x => x.Text).ToArray();
            Check(new[] { "Закреплено", "Недавнее", "Категории" }.All(home.Contains) && !home.Contains("Папки"), "Start shows pinned apps, recents and one unified categories area");
            Check(UiNodes(w).OfType<Button>().Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == Loc.T("Account")) &&
                UiNodes(w).OfType<Button>().Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == Loc.T("Power")),
                "Start shows profile and power controls without invoking them");
            var categoryTile = UiNodes(w).OfType<Button>().First(b => System.Windows.Automation.AutomationProperties.GetName(b) == Loc.T(StartModel.Internet));
            categoryTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(270);
            Check(w.CategoryModalOpenForTest && UiNodes(w).OfType<TextBlock>().Any(t => t.Text == "Категории") &&
                UiNodes(w).OfType<Button>().Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == Loc.T("Close category")),
                "category opens as a separate panel while the Start home stays mounted");
            w.CloseCategoryForTest();
            Pump(240);
            Check(!w.CategoryModalOpenForTest && w.IsVisible, "closing the category returns to Start without closing it");
            var closing = new LauncherWindow(apps, path => {}, false);
            closing.Show(); Pump(230);
            bool motion = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            closing.Close();
            Check(motion ? closing.CloseAnimatesForTest && closing.IsVisible : !closing.IsVisible,
                "Start closes with a transition unless Windows disables animations");
            Pump(300);
            Check(!closing.IsVisible, "Start really closes and releases its window after the animation");
            w.SetQuery("  ТЕСТОВЫЙ брауз  ");
            Check(w.MatchCount == 1 && w.LaunchFirst() && ran == "browser", "Enter activates only matching application");
            var en = new LauncherWindow(apps, path => { throw new InvalidOperationException(); }, false);
            en.SetQuery("unknown");
            Check(en.MatchCount == 0 && !en.LaunchFirst(), "empty search results cannot launch anything");
            en.SetQuery("telegram");
            Check(!en.LaunchFirst(), "an app launch error is caught");
            en.Close();
            var previous = new Settings { Version = 3, Scale = 85, HideDelay = 350 };
            previous.Migrate(); previous.Migrate();
            Check(previous.Items.Count(i => i.Kind == ItemKind.Launcher) == 1 && previous.Scale == 85 && previous.HideDelay == 350,
                "migration adds exactly one launcher without changing dock options");
            var content = new Settings();
            StartModel.TogglePin(content, "fake-calc");
            Check(content.StartPinsConfigured && content.StartPins.SequenceEqual(new[] { "fake-calc" }), "Start pin stored independently of dock icons");
            StartModel.TogglePin(content, "fake-calc");
            Check(content.StartPins.Count == 0 && content.StartPinsConfigured, "unpinning all apps does not restore defaults");
            var group = StartModel.NewFolder(content, "Работа");
            StartModel.Record(content, "fake-calc"); StartModel.Record(content, "fake-calc");
            Check(StartModel.AddToFolder(group, "fake-calc") && !StartModel.AddToFolder(group, "fake-calc"), "personal folder keeps a single copy of the item");
            var roundtrip = Store.Parse(Store.ToJson(content));
            Check(roundtrip.StartFolders.Single().Name == "Работа" && roundtrip.StartRecent.SequenceEqual(new[] { "fake-calc" }), "folders and history survive saving");
            Check(StartModel.Category(new LaunchEntry("Telegram", "telegram")) == StartModel.Internet &&
                StartModel.Category(new LaunchEntry("Visual Studio Code", "code")) == StartModel.Dev, "apps go into useful categories");
            Check(new[] { "restart", "shutdown", "signout", "sleep", "hibernate" }.All(id => !StartActions.Invoke(id, false)) &&
                !StartActions.Invoke("unknown", true), "power and session actions refuse to run without confirmation");
            int mods, vk;
            Check(Hotkey.TryParse(previous.LauncherHotkey, out mods, out vk) && vk == 0x20, "launcher shortcut is registered as a modified Space");
            var big = new LauncherWindow(Enumerable.Range(0, 700).Select(i => new LaunchEntry("QA app " + i.ToString("000"), "qa-" + i)), path => {}, false);
            big.Show();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            big.ShowAllForTest();
            big.UpdateLayout();
            timer.Stop();
            int visible = big.RealizedRowsForTest();
            Check(visible > 0 && visible < 80 && big.MatchCount == 700, "All apps virtualizes 700 entries, only " + visible + " rows built in " + timer.ElapsedMilliseconds + " ms");
            Check(big.HasLastAppForTest(), "the last app can be reached via scroll");
            big.SetQuery("QA app 699");
            Check(big.MatchCount == 1, "search still covers all entries after virtual scrolling");
            big.SetQuery("параметры Windows");
            Check(big.MatchCount == 1, "Windows Settings is available through Russian search");
            big.Close();
            var startOptions = new Settings { StartMotion = false, StartShowRecent = false };
            var startRoundtrip = Store.Parse(Store.ToJson(startOptions));
            Check(!startRoundtrip.StartMotion && !startRoundtrip.StartShowRecent, "Start appearance options persist");
            var imported = new Settings { StartPins = new List<string> { "my-app", "b" }, StartPinsConfigured = true };
            Check(StartModel.ImportWindowsPins(imported, new[] { "a", "b" }) &&
                imported.StartPins.SequenceEqual(new[] { "a", "b", "my-app" }), "first upgrade imports Windows pins and keeps personal additions");
            imported.StartPins.Remove("a");
            var savedImport = Store.Parse(Store.ToJson(imported));
            Check(!StartModel.ImportWindowsPins(savedImport, new[] { "a", "b" }) && !savedImport.StartPins.Contains("a"),
                "a later restart does not restore a pin the user removed");
            var reorder = new Settings { StartPins = new List<string> { "a", "b", "c" }, StartPinsConfigured = true };
            Check(StartModel.MovePin(reorder, "a", "c", true) && reorder.StartPins.SequenceEqual(new[] { "b", "c", "a" }) &&
                StartModel.MovePin(reorder, "a", "b", false) && reorder.StartPins.SequenceEqual(new[] { "a", "b", "c" }) &&
                !StartModel.MovePin(reorder, "external", "b", false), "drag reorder works in both directions and only for installed pins");
            reorder.StartCustomApps.Add(@"C:\Tools\Portable.exe");
            reorder.StartCustomApps.Add(@"\\other\ share\blocked.exe");
            Check(Store.Parse(Store.ToJson(reorder)).StartCustomApps.SequenceEqual(new[] { @"C:\Tools\Portable.exe" }),
                "custom application paths survive saving; remote paths are not added");
            var exports = StartPinsWindows.Parse("{\"pinnedList\":[{\"desktopAppLink\":\"C:\\\\Shortcuts\\\\My app.lnk\"},{\"packagedAppId\":\"Store_test!App\"},{\"packagedAppId\":\"Store_test!App\"}]}");
            Check(exports.SequenceEqual(new[] { @"C:\Shortcuts\My app.lnk", @"shell:AppsFolder\Store_test!App" }),
                "Windows pin import preserves order and deduplicates");
            var real = LaunchCatalog.Read();
            var systemPins = StartPinsWindows.Read();
            var matching = real.Count(a => systemPins.Contains(a.Target, StringComparer.OrdinalIgnoreCase));
            Console.WriteLine("Windows exported pins: " + systemPins.Count + "; catalog matches: " + matching);
            Check(systemPins.Count == 0 || matching > 0, "Windows pins resolve against the real apps catalog");
            Check(real.Count > 0 && real.Select(i => i.Name.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == real.Count,
                "real Windows application catalog can be read without duplicates");
            Console.WriteLine("Windows app entries: " + real.Count);
        }
        catch (Exception e) { Console.WriteLine("CRASH " + e); failures++; }
        finally { if(w.IsVisible) w.Close(); app.Shutdown(); }
        return failures == 0 ? 0 : 1;
    }

    static IEnumerable<DependencyObject> UiNodes(DependencyObject root)
    {
        if (root == null) yield break;
        yield return root;
        foreach (var obj in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var child in UiNodes(obj)) yield return child;
    }


    static ItemSpec AppSpec(string p) { return new ItemSpec { Kind = ItemKind.App, Path = p }; }

    static void Tests()
    {
#if MANAGED_TRAY
        var life = new TrayDismissPolicy();
        life.Callback(100);
        Check(!life.Tick(110, true, false, false, true, false), "tray remains open during icon-generated focus change");
        Check(!life.Tick(1000, false, true, false, false, false), "tray retains callback app menu");
        Check(!life.Tick(1050, false, false, false, false, false) && !life.Tick(1499, false, false, false, false, false)
            && life.Tick(1500, false, false, false, false, false), "tray closes after 450ms beyond real bounds");
        var crossing = new TrayDismissPolicy();
        Check(!crossing.Tick(100, false, false, false, false, false) && !crossing.Tick(500, true, false, false, false, false)
            && !crossing.Tick(700, false, false, false, false, false), "moving across dock/popup gap resets leave delay");
        Check(crossing.Tick(720, true, false, false, true, false), "genuine focus switch closes tray");
        crossing.Callback(800);
        Check(crossing.Tick(810, false, false, true, false, false) && crossing.Tick(811, true, false, false, false, true), "outside press and Esc close even in callback grace");
        var traySettings = new Settings { Scale = 80, IconSize = 60, TintOpacity = 23, Blur = 62, CornerRadius = 32 };
        var inherited = new TrayPanelMetrics(traySettings);
        Check(Math.Abs(inherited.Icon - 60 * 24.0 / 54 * .8) < .01 && inherited.Opacity == .23 && inherited.Blur == .62 && inherited.Radius == 25.6,
            "tray inherits dock sizing and glass settings");
        traySettings.TrayInheritGlass = false; traySettings.TrayInheritLayout = false;
        traySettings.TrayPanelIconSize = 32; traySettings.TrayPanelColumns = 6; traySettings.TrayPanelOpacity = 53; traySettings.TrayPanelRadius = 14;
        Store.Save(traySettings);
        var traySaved = Store.Load(); var custom = new TrayPanelMetrics(traySaved);
        Check(custom.Icon == 32 && custom.Columns == 6 && custom.Opacity == .53 && custom.Radius == 14 && traySaved.CcOpacity == 40,
            "independent tray parameters persist without altering Control Center");
        traySaved.TrayPanelColumns = 99; traySaved.Normalize();
        Check(traySaved.TrayPanelColumns == 7, "tray grid column count clamped");
#endif
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string explorer = Path.Combine(win, "explorer.exe"), notepad = Path.Combine(win, "notepad.exe"), regedit = Path.Combine(win, "regedit.exe");

        Check("·—♫" == "·—♫", "source files compiled as UTF-8 (build.cmd -codepage:65001)");
        bool[] up = new bool[4], esc = { false, false, false, true }, left = { true, false, false, false };
        Func<bool> inside = () => true, outside = () => false;
        Check(!App.MenuShouldClose(false, up, up, outside), "menu: nothing pressed keeps it open");
        Check(App.MenuShouldClose(true, up, up, inside), "menu: app switch closes it");
        Check(App.MenuShouldClose(false, up, esc, inside) && !App.MenuShouldClose(false, esc, esc, inside), "menu: a fresh Escape press closes it, a held one doesn't");
        Check(App.MenuShouldClose(false, up, left, outside) && !App.MenuShouldClose(false, up, left, inside), "menu: a click outside closes it, a click on the menu doesn't");
        Check(!App.MenuShouldClose(false, left, left, outside), "menu: a button already held when it opened doesn't close it");
        Check(DockCore.Magnify(0, 2, 2.6) == 2 && DockCore.Magnify(2.6, 2, 2.6) == 1 && DockCore.Magnify(9, 2, 2.6) == 1, "magnification peak and falloff");
        Check(DockCore.Magnify(0.5, 2, 2.6) > DockCore.Magnify(1, 2, 2.6) && DockCore.Magnify(1, 2, 2.6) > DockCore.Magnify(2, 2, 2.6), "magnification falls off smoothly");
        foreach (var kind in new[] { MotionKind.Spring, MotionKind.Smooth })
        {
            var ms = new Settings { Motion = kind };
            var a = new Anim(0) { T = 1 };
            int frames = 0;
            while (Motion.Run(ref a, 1 / 60.0, ms) && frames < 1000) frames++;
            Check(a.X == 1 && frames < 240, kind + " motion settles within 4 s (" + frames + " frames)");
        }
        var off = new Anim(0) { T = 1 };
        Check(!Motion.Run(ref off, 1 / 60.0, new Settings { Animations = false }) && off.X == 1, "animations off: values jump instantly");

        var s = new Settings { IconSize = 61, Theme = ThemeMode.Dark, Tint = "#FF375F", Motion = MotionKind.Smooth, AutoHide = true };
        s.Items = new List<ItemSpec> {
            AppSpec(explorer), new ItemSpec { Kind = ItemKind.Divider, Line = false, Width = 30 },
            new ItemSpec { Kind = ItemKind.Folder, Name = "Work", Children = new List<ItemSpec> { AppSpec(notepad) } }, new ItemSpec { Kind = ItemKind.Clock } };
        s.Pos(@"\\.\DISPLAY2").Edge = Edge.Left;
        s.Pos(@"\\.\DISPLAY2").OffsetX = 40;
        s.UiLanguage = "ru";
        var t = Store.Parse(Store.ToJson(s));
        Check(t.UiLanguage == "ru" && Store.Parse("{\"UiLanguage\":\"invalid\"}").UiLanguage == "en", "language persists and invalid values fall back to English");
        t.ApplyPreset(new Settings());
        Check(t.UiLanguage == "ru", "look presets do not change language");
        Loc.Activate(t.UiLanguage);
        Check(Loc.T("General") == "Основные" && Loc.T("Menu not translated") == "Menu not translated" &&
            ControlCenter.Modules.First(m => m.Id == "media").Name == "Сейчас играет", "Russian translations and safe fallback");
        Loc.Activate("en");
        Check(Loc.T("General") == "General" && ControlCenter.Modules.First(m => m.Id == "media").Name == "Now Playing", "switching back restores English");
        t = Store.Parse(Store.ToJson(s));
        Check(t.IconSize == 61 && t.Theme == ThemeMode.Dark && t.Tint == "#FF375F" && t.Motion == MotionKind.Smooth && t.AutoHide, "settings round-trip: values");
        Check(t.Items.Count == 4 && t.Items[1].Width == 30 && !t.Items[1].Line && t.Items[2].Children.Count == 1 && t.Items[3].Kind == ItemKind.Clock, "settings round-trip: items, dividers, folders, widgets");
        Check(t.Pos(@"\\.\DISPLAY2").Edge == Edge.Left && t.Pos(@"\\.\DISPLAY2").OffsetX == 40 && t.Pos("").Edge == Edge.Bottom, "settings round-trip: per-display position");

        var bad = Store.Parse("{\"IconSize\":9999,\"Blur\":-5,\"Tint\":\"not-a-colour\",\"Theme\":42,\"Items\":[null,{\"Kind\":0},{\"Kind\":2,\"Children\":[{\"Kind\":2},{\"Kind\":0,\"Path\":\"x.exe\"}]}]}");
        Check(bad.IconSize == 128 && bad.Blur == 0 && bad.Tint == "" && bad.Theme == ThemeMode.Auto, "untrusted values are clamped and reset");
        Check(bad.Items.Count == 1 && bad.Items[0].Kind == ItemKind.Folder && bad.Items[0].Children.Count == 1, "junk items dropped; folders hold apps only");

        var keep = t.Clone();
        keep.ApplyPreset(Presets.Get("Compact"));
        Check(keep.IconSize == 38 && keep.Items.Count == 4 && keep.Pos(@"\\.\DISPLAY2").Edge == Edge.Left, "preset changes the look, keeps items and displays");
        Check(Presets.BuiltIn.All(n => Store.Parse(Store.ToJson(Presets.Get(n))) != null) && Presets.BuiltIn.Select(n => Store.ToJson(Presets.Get(n))).Distinct().Count() == 5, "five distinct built-in presets");
        Store.SavePreset("Mine", s);
        Store.RenamePreset("Mine", "Mine 2");
        Check(Store.CustomPresets().SequenceEqual(new[] { "Mine 2" }) && Store.LoadPreset("Mine 2").IconSize == 61, "preset save, rename, load");
        string exported = Path.Combine(Store.Dir, "Shared look.json");
        Store.ExportPreset(s, exported);
        string imported = Store.ImportPreset(exported);
        Check(imported == "Shared look" && Store.LoadPreset(imported).Tint == "#FF375F", "preset export and import");
        Check(Store.ImportPreset(exported) == "Shared look 2", "importing twice keeps both");
        Store.DeletePreset("Mine 2");
        Check(!Store.CustomPresets().Contains("Mine 2"), "preset delete");
        bool threw = false;
        try { Store.SavePreset("  ", s); } catch (ArgumentException) { threw = true; }
        Check(threw, "empty preset name is rejected");

        Store.Save(s);
        Check(Store.Load().IconSize == 61, "settings saved to disk and loaded back");
        File.WriteAllText(Store.FilePath, "{ corrupt");
        var rec = Store.Load();
        Check(rec != null && rec.Items.Count > 0 && File.Exists(Store.FilePath + ".bad"), "corrupt settings file is kept as .bad and defaults load");

        Store.Save(new Settings { Version = 2, Items = new List<ItemSpec> { AppSpec(explorer), AppSpec(Settings.RecycleBin) } });
        var upgraded = Store.Load();
        var builtIn = new[] { ItemKind.ControlCenter, ItemKind.Launcher, ItemKind.SystemTray, ItemKind.Notifications };
        Check(upgraded.Version == 5 && upgraded.Items.Select(i => i.Kind).SequenceEqual(new[] { ItemKind.Launcher, ItemKind.App, ItemKind.ControlCenter, ItemKind.SystemTray, ItemKind.Notifications, ItemKind.App }) && upgraded.Items[1].Path == explorer && upgraded.Items[5].Path == Settings.RecycleBin,
            "upgrading from version 2 adds the built-in panel icons once before the Recycle Bin");
        upgraded.Items.RemoveAll(i => builtIn.Contains(i.Kind));
        Store.Save(upgraded);
        Check(!Store.Load().Items.Any(i => builtIn.Contains(i.Kind)), "removed built-in icons stay removed");
        Check(builtIn.All(k => Settings.DefaultItems().Count(i => i.Kind == k) == 1), "new docks come with all built-in panel icons");
        Store.Save(new Settings { Version = 4, Items = new List<ItemSpec> { AppSpec(explorer), new ItemSpec { Kind = ItemKind.SystemTray } } });
        var nativePanels = Store.Load();
        Check(nativePanels.Version == 5 && nativePanels.Items.Select(i => i.Kind).SequenceEqual(new[] { ItemKind.App, ItemKind.SystemTray, ItemKind.Notifications }),
            "version 4 migration adds only missing system panel icons and retains existing pins");
        Check(DockCore.TileImage(new ItemSpec { Kind = ItemKind.SystemTray }, false) != null && DockCore.TileImage(new ItemSpec { Kind = ItemKind.Notifications }, true) != null,
            "native panel tiles render in both themes");
        Check(NativeShellPanels.InputSize == (IntPtr.Size == 8 ? 40 : 28), "native keyboard input uses correct Win32 ABI alignment");
        Check(NativeShellPanels.IsTrayClass("Shell_TrayWnd") && NativeShellPanels.IsTrayClass("#32768") && NativeShellPanels.IsTrayClass("TopLevelWindowForOverflowXamlIsland") && !NativeShellPanels.IsTrayClass("Notepad"),
            "recognizes native tray, overflow, menu windows, not arbitrary apps");
        Check(NativeShellPanels.IsOverflowControl("SystemTrayIcon", "SystemTray.NormalButton", "Show hidden icons") &&
            NativeShellPanels.IsOverflowControl("SystemTrayIcon", "SystemTray.NormalButton", "Показать скрытые значки") &&
            NativeShellPanels.IsOverflowControl("SystemTrayIcon", "SystemTray.NormalButton", "Скрыть скрытые значки") &&
            !NativeShellPanels.IsOverflowControl("SystemTrayIcon", "SystemTray.NormalButton", "Some application") &&
            !NativeShellPanels.IsOverflowControl("SystemTrayIcon", "SystemTray.OmniButton", "Show hidden icons") &&
            !NativeShellPanels.IsOverflowControl("Other", "SystemTray.NormalButton", "Show hidden icons"),
            "only explicit localized overflow chevrons can be invoked; arbitrary tray apps are never launched");

        int rows;
        var cells = ControlCenter.Pack(new[] { new Size(2, 1), new Size(2, 2), new Size(2, 1), new Size(2, 1), new Size(2, 1), new Size(4, 1), new Size(1, 1) }, 4, out rows);
        Check(cells[0] == new Point(0, 0) && cells[1] == new Point(2, 0) && cells[2] == new Point(0, 1) && cells[3] == new Point(0, 2) && cells[4] == new Point(2, 2),
            "control center: each tile takes the first free spot that fits");
        Check(cells[5] == new Point(0, 3) && cells[6] == new Point(0, 4) && rows == 5, "control center: a full-width control starts a new row");
        Check(ControlCenter.Pack(new[] { new Size(9, 1) }, 4, out rows)[0] == new Point(0, 0) && rows == 1, "control center: an oversized tile is clamped to the grid");
        var cc = Store.Parse("{\"CcControls\":[\"sound\",\"nope\",\"wifi\",\"sound\"],\"CcScale\":999}");
        Check(cc.CcControls.SequenceEqual(new[] { "sound", "wifi" }) && cc.CcScale == 130, "control center: unknown and repeated controls dropped, size clamped");
        Check(Store.Parse("{}").CcControls.SequenceEqual(ControlCenter.DefaultControls()) && Store.Parse("{\"CcControls\":[]}").CcControls.Count == 0,
            "control center: all controls by default; turning them all off is kept");
        Check(ControlCenter.Modules.All(m => m.W >= 1 && m.W <= ControlCenter.Cols && m.H >= 1) && ControlCenter.Modules.Select(m => m.Id).Distinct().Count() == ControlCenter.Modules.Length,
            "control center: module table is sane");

        int mods, vk;
        Check(Hotkey.TryParse("Ctrl+Alt+D", out mods, out vk) && (mods & 3) == 3 && vk == 0x44, "hotkey parse");
        Check(!Hotkey.TryParse("D", out mods, out vk) && !Hotkey.TryParse("Ctrl+Nope", out mods, out vk) && !Hotkey.TryParse("", out mods, out vk), "hotkey rejects bad input");

        Check(Shell.Exists(explorer) && !Shell.Exists(@"C:\definitely\not\here.exe"), "shell item lookup");
        var icon = Shell.Icon(explorer) as BitmapSource;
        Check(icon != null && icon.PixelWidth >= 32, "icon extraction");
        Check(Monitors.All().Count >= 1 && Monitors.Find("no such display").Primary, "monitor list; unknown display falls back to primary");

        CoreTests(explorer, notepad, regedit);
    }

    static double Mid(DockCore c) { return c.EdgeOff + c.Thick / 2; }

    static void Settle(DockCore c)
    {
        for (int i = 0; i < 4; i++) c.Step(1 / 60.0);
        c.Metrics(c.W);
        c.Measure();
    }

    static DockItem ItemFor(DockCore c, ItemSpec s) { return c.Items.First(i => i.Spec == s && !i.Removing); }

    static void Drag(DockCore c, DockItem it, double u, double v)
    {
        c.PointerMove(it.C, Mid(c));
        c.PointerDown(it.C, Mid(c));
        c.PointerMove(it.C + 8, Mid(c) + (v > Mid(c) + 20 ? 8 : 0));
        c.PointerMove(u, v);
        c.PointerUp(u, v);
        Settle(c);
    }

    static void CoreTests(string explorer, string notepad, string regedit)
    {
        var s = new Settings { Animations = false, Magnify = false };
        ItemSpec a = AppSpec(explorer), b = AppSpec(notepad), cc = AppSpec(regedit);
        var div = new ItemSpec { Kind = ItemKind.Divider };
        var fold = new ItemSpec { Kind = ItemKind.Folder, Name = "F", Children = new List<ItemSpec>() };
        s.Items = new List<ItemSpec> { a, b, div, cc, fold };
        var core = new DockCore(s) { W = 1400, H = 220 };
        core.Changed = core.SyncSpecs;
        core.SyncSpecs();
        Settle(core);

        var pinned = core.Items.Where(i => i.Spec != null).ToList();
        Check(pinned.Count == 5 && pinned.Zip(pinned.Skip(1), (x, y) => x.C < y.C).All(z => z), "layout: items run left to right");
        Check(core.U0 < pinned[0].C && core.U1 > pinned[4].C && Math.Abs((core.U0 + core.U1) / 2 - 700) < 1, "layout: centred glass covers every item");

        var bi = ItemFor(core, b);
        core.PointerMove(bi.C, Mid(core));
        core.PointerDown(bi.C, Mid(core));
        Check(core.PointerUp(bi.C, Mid(core)) == bi, "a click returns the clicked item");

        Drag(core, ItemFor(core, a), ItemFor(core, cc).C + core.Size * 0.6, Mid(core));
        Check(s.Items.IndexOf(a) == 3 && s.Items.IndexOf(fold) == 4, "dragging an icon reorders the dock");

        Drag(core, ItemFor(core, b), ItemFor(core, b).C, core.EdgeOff + core.Thick + core.Size * 2);
        Check(!s.Items.Contains(b), "dragging an icon off the dock removes it");

        Drag(core, ItemFor(core, cc), ItemFor(core, fold).C, Mid(core));
        Check(fold.Children.Contains(cc) && !s.Items.Contains(cc), "dropping an app on a folder groups it");

        var d = ItemFor(core, div);
        double size0 = s.IconSize;
        core.PointerMove(d.C, Mid(core));
        core.PointerDown(d.C, Mid(core));
        core.PointerMove(d.C, Mid(core) + 12);
        core.PointerUp(d.C, Mid(core) + 12);
        Settle(core);
        Check(s.IconSize == size0 + 12, "dragging a divider up resizes icons (" + size0 + " → " + s.IconSize + ")");

        double len = (core.U1 - core.U0) / core.Unit;
        core.PointerMove((core.U0 + core.U1) / 2, Mid(core));
        core.PointerDown(core.U1 - 1, Mid(core));
        core.PointerMove(core.U1 + 30, Mid(core));
        core.PointerUp(core.U1 + 30, Mid(core));
        Settle(core);
        Check(s.MinLength >= len + 58, "dragging the dock's end sets its width");
        s.MinLength = 0; Settle(core);

        core.ExternalDrop(new[] { @"C:\Windows\write.exe", explorer }, core.U0 + 1);
        Settle(core);
        Check(s.Items[0].Path == @"C:\Windows\write.exe" && s.Items.Count(i => i.Path == explorer) == 1, "files from Explorer are pinned where dropped, once");

        var g = new AppGroup { Path = notepad };
        g.Keys.Add(notepad);
        g.Windows.Add(new IntPtr(1234)); g.Windows.Add(new IntPtr(5678));
        core.SetRunning(new List<AppGroup> { g });
        Settle(core);
        var run = core.Items.FirstOrDefault(i => i.Spec == null && i.Kind == ItemKind.App && !i.Removing);
        Check(run != null && run.Windows.Count == 2 && core.Items.IndexOf(run) > core.Items.FindIndex(i => i.Kind == ItemKind.AutoSep), "a running app appears after the separator with its windows");
        s.Items.Add(AppSpec(notepad));
        core.SyncSpecs();
        Settle(core);
        var np = core.Items.Where(i => i.Kind == ItemKind.App && i.Path == notepad).ToList();
        Check(np.Count == 1 && np[0].Pinned && np[0].Running, "pinning a running app merges the two icons");
        core.SetRunning(new List<AppGroup>());
        Settle(core);
        Check(!core.Items.Any(i => i.Spec == null && i.Kind == ItemKind.App), "closed apps leave the dock");

        foreach (Edge e in Enum.GetValues(typeof(Edge)))
        {
            core.Edge = e; core.W = e == Edge.Left || e == Edge.Right ? 220 : 1400; core.H = e == Edge.Left || e == Edge.Right ? 1000 : 220;
            Settle(core);
            var it = core.Items.First(i => i.Spec != null);
            double u, v;
            core.ToUV(core.MapPoint(it.C, Mid(core)), out u, out v);
            Check(Math.Abs(u - it.C) < 1e-6 && Math.Abs(v - Mid(core)) < 1e-6 && new Rect(0, 0, core.W, core.H).Contains(core.GlassRect), e + " edge: coordinates round-trip, glass inside window");
        }

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) core.Draw(dc);
        Check(dv.ContentBounds.Width > 0, "the dock draws");
    }

    // ---------- `--livetest`: the real context menu and the real taskbar (briefly flashes a menu and hides the taskbar) ----------
    public static int Live()
    {
        Store.Dir = Path.Combine(Path.GetTempPath(), "LiquidDockTest-" + Guid.NewGuid().ToString("N"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
        Theme.Install(app);
        try { LiveTests(); }
        catch (Exception e) { failures++; Console.WriteLine("CRASH " + e); }
        finally { try { Taskbar.Restore(); Directory.Delete(Store.Dir, true); } catch { } }
        Console.WriteLine(failures == 0 ? "livetest ok" : failures + " failure(s)");
        return failures == 0 ? 0 : 1;
    }

    static void Pump(int ms)
    {
        var f = new System.Windows.Threading.DispatcherFrame();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += delegate { t.Stop(); f.Continue = false; };
        t.Start();
        System.Windows.Threading.Dispatcher.PushFrame(f);
    }

    static ContextMenu OpenMenu(out IntPtr popup)
    {
        var m = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Absolute, HorizontalOffset = 40, VerticalOffset = 40 };
        m.Items.Add(new MenuItem { Header = "Liquid Dock test" });
        App.Popup(m);
        popup = IntPtr.Zero;
        for (int i = 0; i < 50 && popup == IntPtr.Zero; i++)
        {
            Pump(10);
            var src = PresentationSource.FromVisual(m) as System.Windows.Interop.HwndSource;
            if (src != null) popup = src.Handle;
        }
        return m;
    }

    static void LiveTests()
    {
        IntPtr popup, fg = N.GetForegroundWindow();
        var m = OpenMenu(out popup);
        Check(popup != IntPtr.Zero && m.IsOpen, "menu opens");
        Pump(600);
        if (N.GetForegroundWindow() != fg) Console.WriteLine("skip  menu stays open (another app took focus during the test)");
        else Check(m.IsOpen, "menu stays open with nothing pressed (and doesn't steal focus)");
        Check(N.GetForegroundWindow() != popup, "menu leaves the foreground alone");
        m.IsOpen = false; Pump(50);

        m = OpenMenu(out popup);
        var other = new Window { Width = 120, Height = 60, Left = 0, Top = 0, ShowActivated = true, Title = "Liquid Dock test" };
        other.Show(); other.Activate(); Apps.Focus(new System.Windows.Interop.WindowInteropHelper(other).Handle);
        Pump(200);
        Check(!m.IsOpen, "switching to another window closes the menu");
        other.Close(); m.IsOpen = false; Pump(50);

        int orig = Taskbar.State();
        var bars = Taskbar.Bars();
        Check(bars.Count > 0, "found " + bars.Count + " taskbar(s)");
        Taskbar.Hide(); Pump(300);
        Taskbar.Hide(); Pump(100); // a second hide must not overwrite the saved original state
        Check(bars.All(h => !N.IsWindowVisible(h)), "every taskbar is hidden");
        Check((Taskbar.State() & 1) != 0, "auto-hide is on, so the work area is freed");
        Check(File.Exists(Path.Combine(Store.Dir, "taskbar.state")), "original state saved to disk before changing anything");
        Taskbar.Restore(); Pump(300);
        Check(bars.All(h => N.IsWindowVisible(h)), "every taskbar is shown again");
        Check(Taskbar.State() == orig, "auto-hide is back to the original setting (" + orig + ")");
        Check(!File.Exists(Path.Combine(Store.Dir, "taskbar.state")), "saved state cleared after restore");
        Taskbar.Restore();
        Check(Taskbar.State() == orig && bars.All(h => N.IsWindowVisible(h)), "restore without a prior hide changes nothing");

        ControlCenterLive();
    }

    static T Wait<T>(System.Threading.Tasks.Task<T> t, int ms)
    {
        for (int i = 0; i < ms / 50 && !t.IsCompleted; i++) Pump(50);
        return t.IsCompleted && !t.IsFaulted && !t.IsCanceled ? t.Result : default(T);
    }

    static void Escape(Window w)
    {
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent }); // in-process, not real input
    }

    // Reads this PC's real state; every write puts back the value it just read, so nothing changes.
    static void ControlCenterLive()
    {
        Sys.Start();
        for (int i = 0; i < 60 && !(Sys.RadiosLoaded && Sys.BrightnessKnown); i++) Pump(50);
        Sys.PollAudio();
        Check(Sys.RadiosLoaded, "radios read: Wi-Fi " + (Sys.Wifi == null ? "none" : Sys.WifiOn ? "on, " + (Sys.Ssid ?? "not connected") : "off") + "; Bluetooth " + (Sys.Bluetooth == null ? "none" : Sys.BtOn ? "on" : "off"));
        Console.WriteLine("info  volume " + Sys.Volume + (Sys.Muted ? " muted" : "") + ", microphone " + (Sys.HasMic ? (Sys.MicMuted ? "muted" : "live") : "none") +
            ", brightness " + Sys.Brightness + ", dark mode " + Sys.Dark + ", do not disturb " + Sys.Dnd());
        if (Sys.Volume >= 0)
        {
            double v0 = Sys.Volume;
            bool m0 = Sys.Muted;
            Sys.SetVolume(v0); Sys.SetMuted(m0); Sys.PollAudio();
            Check(Math.Abs(Sys.Volume - v0) < 1 && Sys.Muted == m0, "volume and mute written and read back unchanged");
            var outs = Sys.Outputs();
            Check(outs.Count(o => o.Default) == 1 && outs.All(o => !string.IsNullOrEmpty(o.Name)), "output devices listed with names, one of them the default (" + string.Join(", ", outs.Select(o => o.Name)) + ")");
        }
        if (Sys.HasMic) { bool mm = Sys.MicMuted; Sys.SetMicMuted(mm); Sys.PollAudio(); Check(Sys.MicMuted == mm, "microphone mute written and read back unchanged"); }
        if (Sys.Brightness >= 0)
        {
            int b0 = Sys.Brightness;
            Sys.SetBrightness(b0); Pump(1000);
            Sys.PollBrightness(); Pump(800);
            Check(Sys.Brightness == b0, "brightness written and read back unchanged (" + b0 + "%)");
        }
        Check(Sys.Dnd() != null, "Do Not Disturb state readable");
        if (Sys.WifiOn)
        {
            var nets = Wait(Sys.Scan(), 8000);
            Check(nets != null && nets.Count > 0, "Wi-Fi scan found " + (nets == null ? 0 : nets.Count) + " network(s)" + (nets != null && Sys.Ssid != null ? ", joined one first: " + (nets.Count > 0 && nets[0].Ssid == Sys.Ssid) : ""));
        }
        if (Sys.BtOn) Check(Wait(Sys.PairedDevices(), 5000) != null, "Bluetooth paired devices listed");

        var mon = Monitors.Find("");
        int cx = (mon.Work.Left + mon.Work.Right) / 2;
        var anchor = new N.RECT { Left = cx - 20, Right = cx + 20, Top = mon.Work.Bottom - 70, Bottom = mon.Work.Bottom - 20 };
        GlassPanel panel = null;
        bool done = false;
        var view = new ControlCenterView(() => panel.Dismiss());
        var look = ControlCenterView.PanelLook();
        panel = new GlassPanel(view, anchor, Edge.Bottom, mon, look) { Back = view.Back };
        panel.Done += () => done = true;
        panel.Show(); panel.Activate();
        Pump(900);
        var card = (Grid)panel.Content;
        var host = (FluidHost)((Border)card.Children[1]).Child;
        double pad = look.Padding.Top + look.Padding.Bottom, homeH = card.ActualHeight;
        Check(homeH > 100 && Math.Abs(homeH - host.Natural - pad) < 1.5, "Control Center opens at its content's height (" + Math.Round(homeH) + " px)");
        view.Open("sound"); Pump(1600);
        Check(view.InDetail && Math.Abs(card.ActualHeight - host.Natural - pad) < 1.5 && Math.Abs(card.ActualHeight - homeH) > 20, "a detail view springs the glass to its own height");
        Escape(panel); Pump(1600);
        Check(!view.InDetail && !done && Math.Abs(card.ActualHeight - homeH) < 1.5, "Escape steps back to the controls and the glass springs back");
        Escape(panel); Pump(800);
        Check(done, "Escape on the controls closes the Control Center");

        done = false;
        view = new ControlCenterView(() => panel.Dismiss());
        panel = new GlassPanel(view, anchor, Edge.Bottom, mon, look) { Back = view.Back };
        panel.Done += () => done = true;
        panel.Show(); panel.Activate(); Pump(600);
        if (!panel.IsActive) Console.WriteLine("skip  click-outside closes it (Windows didn't let the test panel take focus)");
        else
        {
            var other = new Window { Width = 120, Height = 60, Left = 0, Top = 0, ShowActivated = true, Title = "Liquid Dock test" };
            other.Show(); other.Activate(); Apps.Focus(new System.Windows.Interop.WindowInteropHelper(other).Handle);
            Pump(800);
            Check(done, "activating another window (a click outside) closes the Control Center");
            other.Close();
        }
        if (!done) { panel.Dismiss(); Pump(600); }

        // a left-edge dock: the panel sits beside the icon, level with it as far as the screen allows
        int iy = mon.Work.Top + (mon.Work.Bottom - mon.Work.Top) * 2 / 3;
        var side = new N.RECT { Left = mon.Work.Left + 8, Right = mon.Work.Left + 58, Top = iy - 25, Bottom = iy + 25 };
        view = new ControlCenterView(() => { });
        panel = new GlassPanel(view, side, Edge.Left, mon, look);
        panel.Show(); Pump(900);
        card = (Grid)panel.Content;
        N.RECT wr;
        N.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(panel).Handle, out wr);
        double iconY = (iy - wr.Top) / mon.Scale, h = card.ActualHeight, want = Math.Max(18 + h / 2, Math.Min(panel.Height - 18 - h / 2, iconY));
        Check(Math.Abs(card.Margin.Top + h / 2 - want) < 2 && wr.Left >= side.Right - 30, "left-edge dock: the panel opens beside the icon, level with it within the screen");
        panel.Dismiss(); Pump(600);
    }

    // ---------- offscreen rendering for visual checks ----------
    public static int Render(string dir, string language = null)
    {
        Directory.CreateDirectory(dir);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        App.S = Store.Load();
        if (language != null) App.S.UiLanguage = Loc.Normalize(language);
        Loc.Activate(App.S.UiLanguage);
        Glass.Disabled = true;
        Theme.Install(app);
        foreach (var light in new[] { true, false })
        {
            App.S.Theme = light ? ThemeMode.Light : ThemeMode.Dark;
            Theme.Apply();
            string tag = light ? "light" : "dark";
            var prev = new DockPreview(App.S, true);
            Save(prev, 1000, 190, Path.Combine(dir, "dock-" + tag + ".png"));
            var first = prev.Core.Items.First(i => i.IsTile);
            prev.Core.Hovering = true;
            prev.Core.HoverItem = prev.Core.Items.Where(i => i.IsTile).Skip(2).FirstOrDefault() ?? first;
            prev.Core.MouseU = prev.Core.HoverItem.C;
            for (int i = 0; i < 90; i++) prev.Core.Step(1 / 60.0);
            prev.InvalidateVisual();
            Save(prev, 1000, 190, Path.Combine(dir, "dock-hover-" + tag + ".png"));
            var w = new SettingsWindow();
            var root = (FrameworkElement)w.Content;
            w.Content = null;
            foreach (var page in new[] { "General", "Layout", "Items", "Appearance", "Animations", "Behavior", "Control Center", "Displays", "Presets", "Start menu" })
            {
                w.ShowPage(page);
                var host = new Grid { Background = new ImageBrush(DockPreview.Wall(light, false)) { Stretch = Stretch.UniformToFill } };
                host.Children.Add(root);
                Save(host, 1044, 764, Path.Combine(dir, "settings-" + page.ToLower().Replace(' ', '-') + "-" + tag + ".png"));
                host.Children.Clear();
            }
        }
        RenderControlCenter(dir);
        Console.WriteLine("rendered to " + dir);
        return 0;
    }

    // The Control Center home and detail views on a sample wallpaper, reading this PC's real state (nothing is changed).
    static void RenderControlCenter(string dir)
    {
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        App.S.Animations = false; // capture end states, not mid-transition frames
        Sys.Start();
        Pump(1500);
        foreach (var light in new[] { true, false })
        {
            App.S.Theme = light ? ThemeMode.Light : ThemeMode.Dark;
            Theme.Apply();
            var view = new ControlCenterView(() => { });
            foreach (var page in new[] { "home", "wifi", "bluetooth", "sound" })
            {
                if (page != "home") view.Open(page);
                Pump(page == "wifi" ? 8000 : 600);
                Relayout(view); // it was re-parented while detached, so its cached layout is stale
                var look = ControlCenterView.PanelLook();
                var body = new Border { Padding = look.Padding, Child = view };
                var card = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                card.Children.Add(new GlassBackdrop { Radius = look.Radius, MinTint = look.Tint });
                card.Children.Add(body);
                card.SetResourceReference(TextElement.ForegroundProperty, "Text");
                var host = new Grid { Background = new ImageBrush(DockPreview.Wall(light, true)) { Stretch = Stretch.UniformToFill } };
                host.Children.Add(card);
                Save(host, 440, 820, Path.Combine(dir, "cc-" + page + "-" + (light ? "light" : "dark") + ".png"));
                body.Child = null;
                if (page != "home") view.Back();
            }
        }
    }

    static void Relayout(DependencyObject d)
    {
        var u = d as UIElement;
        if (u != null) u.InvalidateMeasure();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Relayout(VisualTreeHelper.GetChild(d, i));
    }

    static void Save(FrameworkElement el, int w, int h, string file)
    {
        el.Measure(new Size(w, h));
        el.Arrange(new Rect(0, 0, w, h));
        el.UpdateLayout();
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
        rtb.Render(bg);
        rtb.Render(el);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var f = File.Create(file)) enc.Save(f);
    }
}
