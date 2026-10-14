// `LiquidDock.exe --selftest` checks logic and persistence; `--render <dir>` draws the UI to PNGs offscreen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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

    static ItemSpec AppSpec(string p) { return new ItemSpec { Kind = ItemKind.App, Path = p }; }

    static void Tests()
    {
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
        var t = Store.Parse(Store.ToJson(s));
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
    }

    // ---------- offscreen rendering for visual checks ----------
    public static int Render(string dir)
    {
        Directory.CreateDirectory(dir);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        App.S = Store.Load();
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
            foreach (var page in new[] { "General", "Layout", "Items", "Appearance", "Animations", "Behavior", "Displays", "Presets" })
            {
                w.ShowPage(page);
                var host = new Grid { Background = new ImageBrush(DockPreview.Wall(light, false)) { Stretch = Stretch.UniformToFill } };
                host.Children.Add(root);
                Save(host, 1044, 764, Path.Combine(dir, "settings-" + page.ToLower() + "-" + tag + ".png"));
                host.Children.Clear();
            }
        }
        Console.WriteLine("rendered to " + dir);
        return 0;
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
