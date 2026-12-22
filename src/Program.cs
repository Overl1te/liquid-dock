// Entry point, app-wide coordination, theme resources and the tray icon.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

// Opt into .NET 4.8 behaviour (per-monitor DPI scaling among others); csc doesn't stamp this by itself.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("Liquid Dock")]
[assembly: AssemblyProduct("Liquid Dock")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run();
        if (args.Length > 0 && args[0] == "--qa-language") return SelfTest.LanguageUi();
        if (args.Length > 0 && args[0] == "--qa-launcher") return SelfTest.LauncherUi();
        if (args.Length > 0 && args[0] == "--qa-end-task") return SelfTest.EndTaskUi();
        if (args.Length > 0 && args[0] == "--qa-end-task-window") return SelfTest.EndTaskWindow();
        if (args.Length > 0 && args[0] == "--livetest") return SelfTest.Live();
        if (args.Length > 1 && args[0] == "--render") return SelfTest.Render(args[1], args.Length > 2 ? args[2] : null);
        bool first;
        var mutex = new Mutex(true, @"Local\LiquidDock", out first);
        var open = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LiquidDock.Open");
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LiquidDock.Quit");
        var showStart = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LiquidDock.ShowStart");
        bool quitArg = args.Contains("--quit"), startArg = args.Contains("--show-start"), startupArg = args.Contains("--startup");
        if (!first)
        {
            // A duplicate login launch is quiet; manual second launch still opens Settings.
            if (quitArg) quit.Set(); else if (startArg) showStart.Set(); else if (!startupArg) open.Set();
            return 0;
        }
        if (quitArg) return 0;
#if EXPERIMENTAL_MANAGED_TRAY
        if (args.Length != 1 || args[0] != ManagedTray.Flag || !ManagedTray.Confirm()) return 2;
        Store.Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiquidDockExperimental");
#endif
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher)); // awaits started during startup resume on the UI thread
#if MANAGED_TRAY
        // No prompt or alternate profile on production launch. The existing native
        // overflow remains available if Explorer is not ready or tray init fails.
        try
        {
#endif
        App.Start(app, open);
        ThreadPool.RegisterWaitForSingleObject(quit, delegate { app.Dispatcher.BeginInvoke(new Action(App.Quit)); }, null, -1, true);
        ThreadPool.RegisterWaitForSingleObject(showStart, delegate { app.Dispatcher.BeginInvoke(new Action(App.ShowLauncher)); }, null, -1, false);
        if (startArg) app.Dispatcher.BeginInvoke(new Action(App.ShowLauncher));
        app.Run();
#if MANAGED_TRAY
        }
        finally { ManagedTray.Stop(); Taskbar.Restore(); }
#endif
        GC.KeepAlive(mutex);
        return 0;
    }
}

static class App
{
    public static Settings S = new Settings();
    public static Dock Dock;
    public static SettingsWindow SettingsWin;
    static LauncherWindow launcher;
    static WinStartKey winStart;
    public static bool WinStartActive { get { return winStart != null && winStart.Active; } }
    public static bool LauncherOpen { get { return launcher != null; } }
    public static event Action SettingsChanged = delegate { };
    static Tray tray;
    static DispatcherTimer saveTimer;
    static bool dirty, saveErrorShown;
    public static bool IsQuitting { get; private set; }

    public static void Start(Application app, EventWaitHandle open)
    {
        app.DispatcherUnhandledException += (s, e) => { Store.Log(e.Exception.ToString()); e.Handled = true; }; // a dock should survive a bad icon or a vanished window
        AppDomain.CurrentDomain.UnhandledException += (s, e) => {
            Store.Log("fatal: " + e.ExceptionObject);
#if MANAGED_TRAY
            try { ManagedTray.Stop(); } catch { }
#endif
            try { Taskbar.Restore(); } catch { }
        };
        S = Store.Load();
        Loc.Activate(S.UiLanguage);
        Theme.Install(app);
        saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        saveTimer.Tick += delegate { Save(); };
#if MANAGED_TRAY
        // Start before hiding Explorer's taskbar so tray registration can seed existing icons.
        // Startup can race Explorer; retry once after the dock is rendered when it was not ready.
        ManagedTray.TryStart();
#endif
        Dock = new Dock();
        Dock.Show();
        RefreshWinStart();
        // Render the dock before nonessential shell catalog and radio initialization.
        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (IsQuitting) return;
#if MANAGED_TRAY
            ManagedTray.RetryIfExplorerWasNotReady();
#endif
            tray = new Tray();
            tray.Update();
            StartAssets.Prefetch();
            Sys.Start();
        }));
#if !EXPERIMENTAL_MANAGED_TRAY
        ThreadPool.QueueUserWorkItem(delegate { Startup.MigrateLegacy(); });
#endif
        ThreadPool.RegisterWaitForSingleObject(open, delegate { app.Dispatcher.BeginInvoke(new Action(() => { Dock.SetHidden(false); OpenSettings(null); })); }, null, -1, false);
        app.Exit += delegate { if (winStart != null) winStart.Dispose(); Save(); Dock.Shutdown(); if (tray != null) tray.Dispose(); };
        app.SessionEnding += delegate { Save(); Dock.Shutdown(); }; // release the reserved screen strip on sign-out too
    }

    // Every setting change goes through here: live-apply everywhere, then autosave shortly after.
    public static void Changed()
    {
        Theme.Apply();
        if (Dock != null) { Dock.ApplySettings(); RefreshWinStart(); }
        SettingsChanged();
        if (tray != null) tray.Update();
        dirty = true;
        if (saveTimer != null) { saveTimer.Stop(); saveTimer.Start(); }
    }

    public static void Save()
    {
        if (saveTimer != null) saveTimer.Stop();
        if (!dirty) return;
        dirty = false;
        try { Store.Save(S); }
        catch (Exception e)
        {
            Store.Log("save failed: " + e.Message);
            if (!saveErrorShown) { saveErrorShown = true; MessageBox.Show(Loc.T("Liquid Dock couldn't save your settings.") + "\n\n" + e.Message, "Liquid Dock", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    public static void OpenSettings(string page)
    {
        if (SettingsWin == null)
        {
            SettingsWin = new SettingsWindow();
            SettingsWin.Closed += delegate { SettingsWin = null; };
            SettingsWin.Show();
        }
        if (SettingsWin.WindowState == WindowState.Minimized) SettingsWin.WindowState = WindowState.Normal;
        SettingsWin.Activate();
        if (page != null) SettingsWin.ShowPage(page);
    }

    static void RefreshWinStart()
    {
        if (winStart != null && !S.StartOnWinTap) { winStart.Dispose(); winStart = null; }
        if (winStart == null && S.StartOnWinTap)
        {
            winStart = new WinStartKey(Application.Current.Dispatcher, ToggleLauncher);
            if (!winStart.Active) Store.Log("Win-tap replacement unavailable; Windows keeps its usual Start shortcut.");
        }
    }

    public static void ToggleLauncher()
    {
        if (launcher != null) { launcher.Close(); return; }
        ShowLauncher();
    }

    public static void ShowLauncher()
    {
        if (launcher != null) { launcher.Activate(); return; }
        StartAssets.Prefetch();
        launcher = new LauncherWindow(StartAssets.Apps, Shell.Launch, true, Dock == null ? null : Dock.StartAnchor());
        launcher.Closed += delegate { launcher = null; };
        launcher.Show();
        launcher.Activate();
    }

    public static void SetLanguage(string value)
    {
        value = Loc.Normalize(value);
        if (S.UiLanguage == value) return;
        S.UiLanguage = value;
        Loc.Activate(value);
        if (launcher != null) launcher.Close();
        if (Dock != null) Dock.RefreshLanguage();
        Changed();
        Save();
        // Rebuild the settings tree after the active radio button event finishes.
        Application.Current.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (SettingsWin == null) return;
            var previous = SettingsWin;
            double x = previous.Left, y = previous.Top;
            previous.Close();
            OpenSettings("General");
            if (!double.IsNaN(x) && !double.IsNaN(y)) { SettingsWin.Left = x; SettingsWin.Top = y; }
        }));
    }

    public static void Quit() { IsQuitting = true; Application.Current.Shutdown(); }

    // The dock and tray never take focus, so their menus never see clicks in other apps, Escape or app switches.
    // Taking focus breaks the menu, so instead watch global state while it is open.
    public static void Popup(ContextMenu m)
    {
        IntPtr fg = N.GetForegroundWindow();
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        bool[] was = new bool[4];
        int[] keys = { 0x01, 0x02, 0x04, 0x1B }; // left, right, middle button, Escape
        for (int i = 0; i < 4; i++) was[i] = N.GetAsyncKeyState(keys[i]) < 0;
        watch.Tick += delegate
        {
            var down = keys.Select(k => N.GetAsyncKeyState(k) < 0).ToArray();
            if (MenuShouldClose(N.GetForegroundWindow() != fg, was, down, OverOwnWindow)) m.IsOpen = false;
            was = down;
        };
        m.Opened += delegate { watch.Start(); };
        m.Closed += delegate { watch.Stop(); };
        m.IsOpen = true;
    }

    // Close on an app switch, a fresh Escape press, or a fresh mouse press outside our own windows.
    public static bool MenuShouldClose(bool foregroundChanged, bool[] was, bool[] down, Func<bool> overOwn)
    {
        if (foregroundChanged || (down[3] && !was[3])) return true;
        for (int i = 0; i < 3; i++) if (down[i] && !was[i] && !overOwn()) return true;
        return false;
    }

    // Clicks on our own windows (the menu, its submenus, the dock) are left to WPF.
    static bool OverOwnWindow()
    {
        N.POINT p; N.GetCursorPos(out p);
        uint pid; N.GetWindowThreadProcessId(N.WindowFromPoint(p), out pid);
        return pid == (uint)Process.GetCurrentProcess().Id;
    }
}

static class Theme
{
    public static bool Light = true, Transparency = true;
    static bool sysLight, sysTransparency, read;

    static int Reg(string name, int fallback)
    {
        object o = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, fallback);
        return o is int ? (int)o : fallback;
    }

    // Re-reads the Windows theme; true when it changed since last time.
    public static bool Refresh()
    {
        bool l = Reg("SystemUsesLightTheme", 0) == 1, t = Reg("EnableTransparency", 1) == 1;
        bool changed = read && (l != sysLight || t != sysTransparency);
        sysLight = l; sysTransparency = t; read = true;
        return changed;
    }

    public static void Install(Application app)
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LiquidDock.Styles.xaml"))
            app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(s));
        Apply();
    }

    static Brush B(long argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static void Apply()
    {
        if (!read) Refresh();
        Light = App.S.Theme == ThemeMode.Auto ? sysLight : App.S.Theme == ThemeMode.Light;
        Transparency = sysTransparency;
        var app = Application.Current;
        if (app == null) return;
        var r = app.Resources;
        r["Text"] = B(Light ? 0xFF1D1D1F : 0xFFF5F5F7);
        r["Text2"] = B(Light ? 0xFF6E6E73 : 0xFFA1A1A6);
        r["Text3"] = B(Light ? 0xFF9A9AA0 : 0xFF77777C);
        r["Accent"] = B(Light ? 0xFF007AFF : 0xFF0A84FF);
        r["Card"] = B(Light ? 0xC8FFFFFF : 0x14FFFFFF);
        r["CardStroke"] = B(Light ? 0x12000000 : 0x14FFFFFF);
        r["Sep"] = B(Light ? 0x14000000 : 0x18FFFFFF);
        r["Field"] = B(Light ? 0x0F000000 : 0x1CFFFFFF);
        r["FieldHover"] = B(Light ? 0x1A000000 : 0x2AFFFFFF);
        r["Hover"] = B(Light ? 0x0D000000 : 0x12FFFFFF);
        r["SegmentBg"] = B(Light ? 0xFFFFFFFF : 0xFF5A5A5E);
        r["TrackOff"] = B(Light ? 0x29000000 : 0x38FFFFFF);
        r["Menu"] = B(Light ? 0xF7F6F6F8 : 0xF52A2A2D);
        r["MenuStroke"] = B(Light ? 0x22000000 : 0x30FFFFFF);
        r["Content"] = B(Light ? 0xEEF7F7F9 : 0xE81E1E20);
        r["Wallpaper"] = new LinearGradientBrush(Color.FromRgb(0x2A, 0x5B, 0xD7), Color.FromRgb(0x8E, 0xC5, 0xE8), 35);
        // Control Center: glass modules on the glass panel; "on" controls are solid (white in light mode, accent in dark)
        r["CcTile"] = B(Light ? 0x80FFFFFF : 0x1CFFFFFF);
        r["CcTileHover"] = B(Light ? 0xB0FFFFFF : 0x2CFFFFFF);
        var rim = new LinearGradientBrush(Color.FromArgb((byte)(Light ? 0xD0 : 0x50), 255, 255, 255), Color.FromArgb((byte)(Light ? 0x40 : 0x14), 255, 255, 255), 90);
        rim.Freeze();
        r["CcRim"] = rim;
        r["CcOff"] = B(Light ? 0x1C000000 : 0x26FFFFFF);
        r["CcOn"] = B(Light ? 0xFFFFFFFF : 0xFF0A84FF);
        r["CcOnGlyph"] = B(Light ? 0xFF007AFF : 0xFFFFFFFF);
    }
}

class Tray : IDisposable
{
    Forms.NotifyIcon icon;

    public void Update()
    {
        if (App.S.TrayIcon && icon == null) Create();
        else if (!App.S.TrayIcon && icon != null) Dispose();
    }

    void Create()
    {
        icon = new Forms.NotifyIcon { Text = "Liquid Dock" };
        try { icon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName); }
        catch { icon.Icon = System.Drawing.SystemIcons.Application; }
        icon.MouseUp += (s, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) App.OpenSettings(null);
            else if (e.Button == Forms.MouseButtons.Right) Menu();
        };
        icon.Visible = true;
    }

    void Menu()
    {
        var m = new ContextMenu { Placement = PlacementMode.MousePoint };
        Action<string, Action> add = (h, a) => { var mi = new MenuItem { Header = h }; mi.Click += delegate { a(); }; m.Items.Add(mi); };
        add(Loc.T("Liquid Dock Settings…"), () => App.OpenSettings(null));
        add(App.Dock.UserHidden ? Loc.T("Show Dock") : Loc.T("Hide Dock"), App.Dock.ToggleHidden);
        m.Items.Add(new Separator());
        add(Loc.T("Quit Liquid Dock"), App.Quit);
        App.Popup(m);
    }

    public void Dispose()
    {
        if (icon == null) return;
        icon.Visible = false;
        icon.Dispose();
        icon = null;
    }
}
