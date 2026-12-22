// Windows integration: shell icons and names, running windows, monitors, hotkeys, app-bar space reservation.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class Shell
{
    static readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    static IShellItem Item(string path)
    {
        Guid iid = typeof(IShellItem).GUID;
        IShellItem si;
        return N.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out si) == 0 ? si : null;
    }

    public static bool Exists(string path)
    {
        var si = Item(path);
        if (si == null) return false;
        Marshal.ReleaseComObject(si);
        return true;
    }

    public static bool IsFile(string path) { return !path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("::") && (File.Exists(path) || Directory.Exists(path)); }

    public static string DisplayName(string path)
    {
        string n;
        if (names.TryGetValue(path, out n)) return n;
        n = null;
        try
        {
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            {
                string d = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) n = d.Trim();
            }
            var si = n == null ? Item(path) : null;
            if (si != null)
            {
                try { si.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out n); }
                finally { Marshal.ReleaseComObject(si); }
            }
        }
        catch { }
        if (string.IsNullOrEmpty(n)) n = Path.GetFileNameWithoutExtension(path);
        names[path] = n;
        return n;
    }

    public static string LinkTarget(string lnk)
    {
        string t;
        if (targets.TryGetValue(lnk, out t)) return t;
        t = null;
        try
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try { t = (string)sh.CreateShortcut(lnk).TargetPath; }
            finally { Marshal.FinalReleaseComObject(sh); }
        }
        catch { }
        targets[lnk] = t;
        return t;
    }

    public static ImageSource Icon(string path)
    {
        ImageSource cached;
        if (path == null) return null;
        if (icons.TryGetValue(path, out cached)) return cached;
        var img = LoadIcon(path, 256);
        icons[path] = img;
        return img;
    }

    internal static ImageSource LoadIcon(string path, int size)
    {
        ImageSource img = null;
        var si = Item(path);
        if (si != null)
        {
            try
            {
                IntPtr hb;
                ((IShellItemImageFactory)si).GetImage(new N.SIZE { cx = size, cy = size }, 0x4 /* SIIGBF_ICONONLY */, out hb);
                try { img = ToBitmap(hb); } finally { N.DeleteObject(hb); }
            }
            catch { }
            finally { Marshal.ReleaseComObject(si); }
        }
        return img;
    }

    static BitmapSource ToBitmap(IntPtr hb)
    {
        N.BITMAP bm;
        N.GetObject(hb, Marshal.SizeOf(typeof(N.BITMAP)), out bm);
        int w = bm.bmWidth, h = bm.bmHeight;
        var bi = new N.BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 }; // negative height = top-down rows
        var px = new byte[w * h * 4];
        IntPtr dc = N.GetDC(IntPtr.Zero);
        N.GetDIBits(dc, hb, 0, (uint)h, px, ref bi, 0);
        N.ReleaseDC(IntPtr.Zero, dc);
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[(y * w + x) * 4 + 3] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        if (x1 < 0) { for (int i = 3; i < px.Length; i += 4) px[i] = 255; x0 = y0 = 0; x1 = w - 1; y1 = h - 1; } // icon without alpha
        BitmapSource bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        // Apps that only ship a 32/48px icon come back as a small glyph in a 256px canvas: crop so it fills its tile.
        int side = Math.Max(x1 - x0, y1 - y0) + 1;
        if (side < w * 0.6)
        {
            side = Math.Min(w, (int)(side * 1.08));
            int cx = (x0 + x1) / 2 - side / 2, cy = (y0 + y1) / 2 - side / 2;
            bs = new CroppedBitmap(bs, new Int32Rect(Math.Max(0, Math.Min(w - side, cx)), Math.Max(0, Math.Min(h - side, cy)), side, side));
        }
        bs.Freeze();
        return bs;
    }

    public static void Launch(string path)
    {
        bool shellName = path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || path.StartsWith("::");
        var psi = shellName ? new ProcessStartInfo("explorer.exe", path) : new ProcessStartInfo(path) { UseShellExecute = true };
        if (!shellName && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) psi.WorkingDirectory = Path.GetDirectoryName(path);
        Process.Start(psi);
    }
}

class AppGroup
{
    public string Path;
    public readonly HashSet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public readonly List<IntPtr> Windows = new List<IntPtr>(); // z-order, topmost first
}

static class Apps
{
    static readonly Dictionary<uint, string[]> procCache = new Dictionary<uint, string[]>();
    static readonly uint myPid = (uint)Process.GetCurrentProcess().Id;
    internal static readonly string SettingsApplicationPath = Process.GetCurrentProcess().MainModule.FileName;

    // Same rules Alt+Tab uses: visible, unowned, not a tool window, not cloaked, has a title.
    static bool IsAppWindow(IntPtr h)
    {
        if (!N.IsWindowVisible(h) || N.GetWindowTextLength(h) == 0) return false;
        int ex = N.GetWindowLong(h, N.GWL_EXSTYLE);
        bool appWin = (ex & N.WS_EX_APPWINDOW) != 0;
        if ((ex & N.WS_EX_TOOLWINDOW) != 0) return false;
        if (!appWin && (N.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero || (ex & N.WS_EX_NOACTIVATE) != 0)) return false;
        int cloaked;
        if (N.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0) return false;
        return !IsShell(h);
    }

    public static bool IsShell(IntPtr h)
    {
        string cls = N.ClassOf(h);
        return cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
    }

    static string[] ProcInfo(uint pid)
    {
        string[] r;
        if (procCache.TryGetValue(pid, out r)) return r;
        r = new string[2];
        IntPtr h = N.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024); int n = sb.Capacity;
                if (N.QueryFullProcessImageName(h, 0, sb, ref n)) r[0] = sb.ToString();
                var ab = new StringBuilder(256); int an = ab.Capacity;
                if (N.GetApplicationUserModelId(h, ref an, ab) == 0) r[1] = ab.ToString(); // packaged apps only
            }
            finally { N.CloseHandle(h); }
        }
        procCache[pid] = r;
        return r;
    }

    static string WindowAumid(IntPtr h)
    {
        Guid iid = typeof(IPropertyStore).GUID;
        IPropertyStore ps;
        if (N.SHGetPropertyStoreForWindow(h, ref iid, out ps) != 0 || ps == null) return null;
        try
        {
            var key = new N.PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
            N.PROPVARIANT v;
            ps.GetValue(ref key, out v);
            string s = v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : null;
            N.PropVariantClear(ref v);
            return s;
        }
        catch { return null; }
        finally { Marshal.ReleaseComObject(ps); }
    }

    public static List<AppGroup> Running()
    {
        var groups = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<uint>();
        N.EnumWindows((h, l) =>
        {
            if (!IsAppWindow(h)) return true;
            uint pid;
            N.GetWindowThreadProcessId(h, out pid);
            if (pid == myPid) return true;
            seen.Add(pid);
            var info = ProcInfo(pid);
            string exe = info[0], aumid = info[1];
            if (N.ClassOf(h) == "ApplicationFrameWindow") { exe = null; aumid = WindowAumid(h); } // UWP host frame: the app is the frame's AUMID
            if (exe == null && aumid == null) return true;
            string path = aumid != null ? @"shell:AppsFolder\" + aumid : exe;
            AppGroup g;
            if (!groups.TryGetValue(path, out g))
            {
                g = new AppGroup { Path = path };
                g.Keys.Add(path);
                if (exe != null) g.Keys.Add(exe);
                groups[path] = g;
            }
            g.Windows.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (var pid in procCache.Keys.Where(p => !seen.Contains(p)).ToList()) procCache.Remove(pid);

        // Keep buttons for internal surfaces out of the dock. The real Settings window is the one exception.
        var settings = App.SettingsWin;
        IntPtr settingsHandle = settings == null ? IntPtr.Zero : settings.DockWindowHandle;
        if (settingsHandle != IntPtr.Zero && N.IsWindowVisible(settingsHandle))
        {
            var entry = new AppGroup { Path = SettingsApplicationPath };
            entry.Keys.Add(SettingsApplicationPath);
            entry.Windows.Add(settingsHandle);
            groups[SettingsApplicationPath] = entry;
        }
        return groups.Values.ToList();
    }

    public static void Focus(IntPtr h)
    {
        if (N.IsIconic(h)) N.ShowWindow(h, N.SW_RESTORE);
        if (N.SetForegroundWindow(h)) return;
        // An empty input event makes us the last-input process, which Windows requires for focus changes.
        var input = new N.INPUT { type = 0 };
        N.SendInput(1, ref input, Marshal.SizeOf(typeof(N.INPUT)));
        N.SetForegroundWindow(h);
    }

    // A borderless window covering its whole monitor, or a D3D exclusive / presentation-mode app.
    public static bool FullscreenOn(IntPtr monitor)
    {
        int st;
        if (N.SHQueryUserNotificationState(out st) == 0 && (st == 3 || st == 4)) return true;
        IntPtr fg = N.GetForegroundWindow();
        if (fg == IntPtr.Zero || IsShell(fg) || N.MonitorFromWindow(fg, 2) != monitor) return false;
        uint pid; N.GetWindowThreadProcessId(fg, out pid);
        if (pid == myPid) return false;
        N.RECT r; N.GetWindowRect(fg, out r);
        var m = Monitors.ByHandle(monitor);
        bool covers = m != null && r.Left <= m.Bounds.Left && r.Top <= m.Bounds.Top && r.Right >= m.Bounds.Right && r.Bottom >= m.Bounds.Bottom;
        return covers && (N.GetWindowLong(fg, N.GWL_STYLE) & 0xC00000) != 0xC00000; // no caption = not just maximized
    }
}

class MonitorInfo
{
    public IntPtr Handle;
    public string Id, Label;
    public N.RECT Bounds, Work;
    public bool Primary;
    public double Scale = 1; // device pixels per DIP
}

static class Monitors
{
    public static List<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        N.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref N.RECT r, IntPtr d) =>
        {
            var mi = new N.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(N.MONITORINFOEX)) };
            if (!N.GetMonitorInfo(h, ref mi)) return true;
            uint dx, dy;
            double scale = N.GetDpiForMonitor(h, 0 /* effective */, out dx, out dy) == 0 ? dx / 96.0 : 1;
            list.Add(new MonitorInfo { Handle = h, Id = mi.szDevice, Bounds = mi.rcMonitor, Work = mi.rcWork, Primary = (mi.dwFlags & 1) != 0, Scale = scale });
            return true;
        }, IntPtr.Zero);
        list = list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
        for (int i = 0; i < list.Count; i++)
            list[i].Label = Loc.T("Display ") + (i + 1) + "  ·  " + list[i].Bounds.Width + " × " + list[i].Bounds.Height + (list[i].Primary ? Loc.T("  ·  Primary") : "");
        return list;
    }

    // "" or an unplugged display falls back to the primary one.
    public static MonitorInfo Find(string id)
    {
        var all = All();
        return all.FirstOrDefault(m => m.Id == id && id != "") ?? all.FirstOrDefault(m => m.Primary) ?? all.FirstOrDefault()
            ?? new MonitorInfo { Id = "", Bounds = new N.RECT { Right = 1920, Bottom = 1080 }, Work = new N.RECT { Right = 1920, Bottom = 1040 } };
    }

    public static MonitorInfo ByHandle(IntPtr h) { return All().FirstOrDefault(m => m.Handle == h); }
}

static class Hotkey
{
    // "Ctrl+Alt+D" -> RegisterHotKey arguments. Empty string = no shortcut.
    public static bool TryParse(string text, out int mods, out int vk)
    {
        mods = 0x4000; vk = 0; // MOD_NOREPEAT
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+'))
        {
            string p = raw.Trim();
            if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) mods |= 2;
            else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) mods |= 1;
            else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= 4;
            else if (p.Equals("Win", StringComparison.OrdinalIgnoreCase)) mods |= 8;
            else
            {
                Key k;
                if (!Enum.TryParse(p, true, out k)) return false;
                vk = KeyInterop.VirtualKeyFromKey(k);
            }
        }
        return vk != 0 && (mods & 0xF) != 0;
    }

    public static string Format(ModifierKeys m, Key k)
    {
        var parts = new List<string>();
        if ((m & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((m & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((m & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((m & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(k.ToString());
        return string.Join("+", parts);
    }
}

// Reserves a strip of the screen so maximized windows stop at the dock (like the taskbar does).
class AppBar
{
    public static readonly int Message = N.RegisterWindowMessage("LiquidDock.AppBar");
    IntPtr owner;
    N.RECT last;

    public N.RECT Reserve(IntPtr hwnd, Edge edge, N.RECT monitor, int thick)
    {
        var d = new N.APPBARDATA { cbSize = Marshal.SizeOf(typeof(N.APPBARDATA)), hWnd = hwnd };
        if (owner != hwnd)
        {
            Remove();
            d.uCallbackMessage = Message;
            N.SHAppBarMessage(0 /* ABM_NEW */, ref d);
            owner = hwnd;
        }
        d.uEdge = edge == Edge.Left ? 0 : edge == Edge.Top ? 1 : edge == Edge.Right ? 2 : 3;
        d.rc = monitor;
        Fit(ref d.rc, edge, thick);
        N.SHAppBarMessage(2 /* ABM_QUERYPOS */, ref d); // Windows moves the strip off the taskbar
        Fit(ref d.rc, edge, thick);
        if (!d.rc.SameAs(last)) { N.SHAppBarMessage(3 /* ABM_SETPOS */, ref d); last = d.rc; }
        return d.rc;
    }

    static void Fit(ref N.RECT r, Edge edge, int thick)
    {
        if (edge == Edge.Bottom) r.Top = r.Bottom - thick;
        else if (edge == Edge.Top) r.Bottom = r.Top + thick;
        else if (edge == Edge.Left) r.Right = r.Left + thick;
        else r.Left = r.Right - thick;
    }

    public void Remove()
    {
        if (owner == IntPtr.Zero) return;
        var d = new N.APPBARDATA { cbSize = Marshal.SizeOf(typeof(N.APPBARDATA)), hWnd = owner };
        N.SHAppBarMessage(1 /* ABM_REMOVE */, ref d);
        owner = IntPtr.Zero; last = new N.RECT();
    }
}

// Hides Explorer's taskbars (every monitor) while the dock runs. Auto-hide frees the work area; SW_HIDE stops the
// auto-hidden bar sliding back in. The user's original auto-hide state is written to disk first, so it survives a crash.
static class Taskbar
{
    const int ABM_GETSTATE = 4, ABM_SETSTATE = 10, ABS_AUTOHIDE = 1, SW_HIDE = 0, SW_SHOWNA = 8;
    static string StateFile { get { return Path.Combine(Store.Dir, "taskbar.state"); } }

    public static List<IntPtr> Bars()
    {
        var list = new List<IntPtr>();
        N.EnumWindows((h, l) => {
            string c = N.ClassOf(h);
            if (c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd") return true;
            uint pid; N.GetWindowThreadProcessId(h, out pid);
            try { using (var p = Process.GetProcessById((int)pid)) if (string.Equals(p.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase)) list.Add(h); }
            catch { }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static N.APPBARDATA Data(int state)
    {
        var bars = Bars();
        return new N.APPBARDATA { cbSize = Marshal.SizeOf(typeof(N.APPBARDATA)), hWnd = bars.Count > 0 ? bars[0] : IntPtr.Zero, lParam = (IntPtr)state };
    }
    public static int State() { var d = Data(0); return (int)N.SHAppBarMessage(ABM_GETSTATE, ref d); }
    static void SetState(int s) { var d = Data(s); N.SHAppBarMessage(ABM_SETSTATE, ref d); }

    // Called every poll: Explorer re-shows the bar after restarts, display changes and the Win key.
    public static void Hide()
    {
        if (Bars().Count == 0) return; // Explorer has not created the taskbar yet.
        try
        {
            if (!File.Exists(StateFile)) { Directory.CreateDirectory(Store.Dir); File.WriteAllText(StateFile, State().ToString()); }
        }
        catch (Exception e) { Store.Log("taskbar: can't save its state, leaving it alone: " + e.Message); return; }
        int st = State();
        if ((st & ABS_AUTOHIDE) == 0) SetState(st | ABS_AUTOHIDE);
        foreach (var h in Bars()) if (N.IsWindowVisible(h)) N.ShowWindow(h, SW_HIDE);
    }

    // Keep the saved pre-dock state, but expose the authentic Explorer tray while the user needs it.
    public static void ShowTemporarily()
    {
        var bars = Bars(); if (bars.Count == 0) return;
        try
        {
            if (!File.Exists(StateFile)) { Directory.CreateDirectory(Store.Dir); File.WriteAllText(StateFile, State().ToString()); }
        }
        catch (Exception e) { Store.Log("taskbar: can't save its state: " + e.Message); return; }
        if ((State() & ABS_AUTOHIDE) != 0) SetState(State() & ~ABS_AUTOHIDE);
        foreach (var h in bars) N.ShowWindow(h, SW_SHOWNA);
    }

    public static void Restore()
    {
        if (!File.Exists(StateFile)) return; // we never touched it
        int orig;
        try { int.TryParse(File.ReadAllText(StateFile).Trim(), out orig); } catch { return; }
        SetState(orig);
        foreach (var h in Bars()) N.ShowWindow(h, SW_SHOWNA);
        try { File.Delete(StateFile); } catch (Exception e) { Store.Log("taskbar: " + e.Message); }
    }
}
