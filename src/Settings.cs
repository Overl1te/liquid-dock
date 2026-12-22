// Settings model, persistence, presets and the Run-key startup toggle.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

public enum Edge { Bottom, Left, Right, Top }
public enum Align { Center, Start, End }
public enum ThemeMode { Auto, Light, Dark }
public enum MotionKind { Smooth, Spring }
public enum HideStyle { Slide, Fade, SlideFade }
public enum MaximizedMode { Overlap, Hide, Reserve }
public enum ItemKind { App, Divider, Folder, Clock, Battery, Media, AutoSep, ControlCenter, Launcher, SystemTray, Notifications }

[AttributeUsage(AttributeTargets.Field)] public class NotInPresetAttribute : Attribute { }

public class ItemSpec
{
    public ItemKind Kind;
    public string Path, Name;          // Name: custom label, empty = automatic
    public bool Line = true;            // divider: draw a line
    public double Width = 16;           // divider: space it takes, px
    public List<ItemSpec> Children;     // folder contents (apps only)
}

public class DisplayPos
{
    public Edge Edge = Edge.Bottom;
    public Align Align = Align.Center;
    public double OffsetX, OffsetY;
}

public class Settings
{
    // General
    [NotInPreset] public string LauncherHotkey = "Ctrl+Alt+Space";
    [NotInPreset] public bool StartMotion = true, StartShowRecent = true;
    [NotInPreset] public bool StartOnWinTap;
    [NotInPreset] public bool StartShowPinned = true, StartShowCategories = true, StartCategoryMotion = true, StartCloseMotion = true;
    [NotInPreset] public bool StartCloseOutside = true, StartSearchSettings = true, StartSearchDocuments = true;
    [NotInPreset] public double StartWidth = 860, StartHeight = 770, StartOpacity = 90, StartDockGap = 4, StartCategoryGap = 16;
    [NotInPreset] public bool StartPinsConfigured, StartWindowsPinsImported;
    [NotInPreset] public List<string> StartPins = new List<string>();
    [NotInPreset] public List<string> StartCustomApps = new List<string>();
    [NotInPreset] public List<string> StartRecent = new List<string>();
    [NotInPreset] public List<StartFolder> StartFolders = new List<StartFolder>();
    [NotInPreset] public string UiLanguage = "en";
    [NotInPreset] public bool TrayIcon = true;
    [NotInPreset] public string ToggleHotkey = "Ctrl+Alt+D", SettingsHotkey = "Ctrl+Alt+S";
    public bool Labels = true;
    // Layout (px at 100 % scale)
    public double IconSize = 54, Scale = 100, Spacing = 10, PaddingX = 10, PaddingY = 9, CornerRadius = 26, MinLength = 0, EdgeOffset = 8;
    // Appearance
    public ThemeMode Theme = ThemeMode.Auto;
    public string Tint = "";            // "" = automatic (white glass in light mode, graphite in dark)
    public double TintOpacity = 16, Blur = 100, Reflection = 60, Border = 70, Shadow = 40;
    public bool Indicators = true, WindowDots = true;
    // Animations
    public bool Animations = true, Magnify = true, Bounce = true;
    public double Magnification = 160, WaveWidth = 2.6, Speed = 100, Springiness = 30, Lift = 0;
    public MotionKind Motion = MotionKind.Spring;
    public HideStyle HideStyle = HideStyle.Slide;
    // Behavior
    public bool AutoHide, AlwaysOnTop = true, HideInFullscreen = true;
    public double RevealDelay = 150, HideDelay = 700;
    public MaximizedMode Maximized = MaximizedMode.Overlap;
    [NotInPreset] public bool HideTaskbar = true;
    // Displays: "" = primary; positions are remembered per display
    [NotInPreset] public string Monitor = "";
    [NotInPreset] public Dictionary<string, DisplayPos> Displays = new Dictionary<string, DisplayPos>();
    // Items
    [NotInPreset] public List<ItemSpec> Items = new List<ItemSpec>();
    // Control Center: the controls shown, in order, and the panel's look
    [NotInPreset] public List<string> CcControls = ControlCenter.DefaultControls();
    public double CcOpacity = 40, CcRadius = 30, CcScale = 100;
#if MANAGED_TRAY
    public bool TrayInheritLayout = true, TrayInheritGlass = true;
    public double TrayPanelIconSize = 24, TrayPanelColumns = 5, TrayPanelSpacing = 10, TrayPanelPadding = 8;
    public double TrayPanelScale = 100, TrayPanelOpacity = 40, TrayPanelRadius = 26, TrayPanelBlur = 100;
#endif
    [NotInPreset] public int Version = 5;

    public static readonly Dictionary<string, double[]> Ranges = new Dictionary<string, double[]>
    {
        { "IconSize", new double[] { 24, 128 } }, { "Scale", new double[] { 50, 200 } }, { "Spacing", new double[] { 0, 40 } },
        { "PaddingX", new double[] { 0, 40 } }, { "PaddingY", new double[] { 0, 40 } }, { "CornerRadius", new double[] { 0, 64 } },
        { "MinLength", new double[] { 0, 2400 } }, { "EdgeOffset", new double[] { 0, 120 } },
        { "TintOpacity", new double[] { 0, 100 } }, { "Blur", new double[] { 0, 100 } }, { "Reflection", new double[] { 0, 100 } },
        { "Border", new double[] { 0, 100 } }, { "Shadow", new double[] { 0, 100 } },
        { "Magnification", new double[] { 100, 260 } }, { "WaveWidth", new double[] { 1, 6 } }, { "Speed", new double[] { 25, 300 } },
        { "Springiness", new double[] { 0, 100 } }, { "Lift", new double[] { 0, 24 } },
        { "RevealDelay", new double[] { 0, 1500 } }, { "HideDelay", new double[] { 0, 3000 } },
        { "StartWidth", new double[] { 580, 1180 } }, { "StartHeight", new double[] { 450, 980 } },
        { "StartOpacity", new double[] { 70, 100 } }, { "StartDockGap", new double[] { 0, 40 } },
        { "StartCategoryGap", new double[] { 6, 40 } },
        { "CcOpacity", new double[] { 0, 100 } }, { "CcRadius", new double[] { 12, 40 } }, { "CcScale", new double[] { 80, 130 } },
#if MANAGED_TRAY
        { "TrayPanelIconSize", new double[] { 16, 52 } }, { "TrayPanelColumns", new double[] { 3, 7 } },
        { "TrayPanelSpacing", new double[] { 2, 24 } }, { "TrayPanelPadding", new double[] { 2, 24 } },
        { "TrayPanelScale", new double[] { 60, 150 } }, { "TrayPanelOpacity", new double[] { 0, 100 } },
        { "TrayPanelRadius", new double[] { 0, 64 } }, { "TrayPanelBlur", new double[] { 0, 100 } },
#endif
    };

    public double Get(string field) { return (double)typeof(Settings).GetField(field).GetValue(this); }

    public void Set(string field, double v)
    {
        double[] r;
        if (Ranges.TryGetValue(field, out r)) v = Math.Max(r[0], Math.Min(r[1], v));
        typeof(Settings).GetField(field).SetValue(this, v);
    }

    public DisplayPos Pos(string monitorId)
    {
        DisplayPos p;
        if (!Displays.TryGetValue(monitorId ?? "", out p)) { p = new DisplayPos(); Displays[monitorId ?? ""] = p; }
        return p;
    }

    // Copies look/layout/behaviour from a preset; items, displays and shortcuts stay.
    public void ApplyPreset(Settings p)
    {
        foreach (var f in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (!f.IsDefined(typeof(NotInPresetAttribute), false)) f.SetValue(this, f.GetValue(p));
    }

    // Everything loaded from disk or imported passes through here: clamp, fill gaps, drop junk.
    public void Normalize()
    {
        UiLanguage = Loc.Normalize(UiLanguage);
        StartModel.Normalize(this);
        foreach (var kv in Ranges) Set(kv.Key, double.IsNaN(Get(kv.Key)) ? new Settings().Get(kv.Key) : Get(kv.Key));
        if (!Enum.IsDefined(typeof(ThemeMode), Theme)) Theme = ThemeMode.Auto;
        if (!Enum.IsDefined(typeof(MotionKind), Motion)) Motion = MotionKind.Spring;
        if (!Enum.IsDefined(typeof(HideStyle), HideStyle)) HideStyle = HideStyle.Slide;
        if (!Enum.IsDefined(typeof(MaximizedMode), Maximized)) Maximized = MaximizedMode.Overlap;
        if (Tint == null || (Tint != "" && ParseColor(Tint) == null)) Tint = "";
        LauncherHotkey = LauncherHotkey ?? ""; ToggleHotkey = ToggleHotkey ?? ""; SettingsHotkey = SettingsHotkey ?? ""; Monitor = Monitor ?? "";
        if (Displays == null) Displays = new Dictionary<string, DisplayPos>();
        foreach (var k in Displays.Keys.ToList())
        {
            var p = Displays[k];
            if (p == null) { Displays.Remove(k); continue; }
            if (!Enum.IsDefined(typeof(Edge), p.Edge)) p.Edge = Edge.Bottom;
            if (!Enum.IsDefined(typeof(Align), p.Align)) p.Align = Align.Center;
            p.OffsetX = Math.Max(-4000, Math.Min(4000, p.OffsetX)); p.OffsetY = Math.Max(-4000, Math.Min(4000, p.OffsetY));
        }
        Items = CleanItems(Items, true);
        CcControls = CcControls == null ? ControlCenter.DefaultControls() : CcControls.Where(ControlCenter.Known).Distinct().ToList();
#if MANAGED_TRAY
        TrayPanelColumns = Math.Round(TrayPanelColumns);
#endif
    }

    public const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    // Settings from version 2 get the Control Center icon once, just before the Recycle Bin when that ends the dock.
    public void Migrate()
    {
        if (Version < 3 && !Items.Any(i => i.Kind == ItemKind.ControlCenter))
        {
            int at = Items.Count > 0 && Items[Items.Count - 1].Path == RecycleBin ? Items.Count - 1 : Items.Count;
            Items.Insert(at, new ItemSpec { Kind = ItemKind.ControlCenter });
        }
        if (Version < 4 && !Items.Any(i => i.Kind == ItemKind.Launcher))
            Items.Insert(0, new ItemSpec { Kind = ItemKind.Launcher });
        if (Version < 5) AddShellPanelItems(Items);
        Version = 5;
    }

    // Native system panels, added just once when upgrading; explicit removal remains respected.
    static void AddShellPanelItems(List<ItemSpec> items)
    {
        int at = items.Count > 0 && items[items.Count - 1].Path == RecycleBin ? items.Count - 1 : items.Count;
        foreach (var kind in new[] { ItemKind.SystemTray, ItemKind.Notifications })
            if (!items.Any(i => i.Kind == kind)) items.Insert(at++, new ItemSpec { Kind = kind });
    }

    static List<ItemSpec> CleanItems(List<ItemSpec> list, bool topLevel)
    {
        var r = new List<ItemSpec>();
        if (list == null) return r;
        foreach (var it in list)
        {
            if (it == null || !Enum.IsDefined(typeof(ItemKind), it.Kind) || it.Kind == ItemKind.AutoSep) continue;
            if (it.Kind == ItemKind.App && string.IsNullOrWhiteSpace(it.Path)) continue;
            if (!topLevel && it.Kind != ItemKind.App) continue; // folders hold apps only
            it.Width = Math.Max(2, Math.Min(80, double.IsNaN(it.Width) ? 16 : it.Width));
            it.Children = it.Kind == ItemKind.Folder ? CleanItems(it.Children, false) : null;
            r.Add(it);
        }
        return r;
    }

    public static System.Windows.Media.Color? ParseColor(string hex)
    {
        try { return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex); }
        catch { return null; }
    }

    public Settings Clone() { return Store.Parse(Store.ToJson(this)); }

    public static List<ItemSpec> DefaultItems()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var apps = new[] {
            Path.Combine(win, "explorer.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
            @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            @"shell:AppsFolder\Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
            @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" };
        var r = apps.Where(Shell.Exists).Select(p => new ItemSpec { Kind = ItemKind.App, Path = p }).ToList();
        r.Insert(0, new ItemSpec { Kind = ItemKind.Launcher });
        r.Add(new ItemSpec { Kind = ItemKind.Divider });
        r.Add(new ItemSpec { Kind = ItemKind.ControlCenter });
        AddShellPanelItems(r);
        if (Shell.Exists(RecycleBin)) r.Add(new ItemSpec { Kind = ItemKind.App, Path = RecycleBin });
        return r;
    }
}

static class Presets
{
    public static readonly string[] BuiltIn = { "Liquid Glass", "Minimal", "Classic macOS", "Compact", "Dark Glass" };

    public static Settings Get(string name)
    {
        var s = new Settings(); // defaults are the Liquid Glass look
        switch (name)
        {
            case "Minimal":
                s.TintOpacity = 6; s.Reflection = 20; s.Border = 35; s.Shadow = 12; s.Magnify = false; s.IconSize = 46;
                s.Spacing = 8; s.CornerRadius = 20; s.WindowDots = false; s.Motion = MotionKind.Smooth; break;
            case "Classic macOS":
                s.TintOpacity = 30; s.Reflection = 35; s.Border = 45; s.Shadow = 50; s.Magnification = 200; s.IconSize = 50;
                s.Spacing = 6; s.PaddingX = 8; s.PaddingY = 6; s.CornerRadius = 14; s.EdgeOffset = 0; s.Motion = MotionKind.Smooth; break;
            case "Compact":
                s.IconSize = 38; s.Spacing = 5; s.PaddingX = 6; s.PaddingY = 5; s.CornerRadius = 15; s.Magnification = 135; s.EdgeOffset = 4; break;
            case "Dark Glass":
                s.Theme = ThemeMode.Dark; s.Tint = "#1C1C1E"; s.TintOpacity = 55; s.Reflection = 35; s.Border = 40; s.Shadow = 60; break;
        }
        return s;
    }
}

static class Store
{
    public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiquidDock"); // the self-test points this at a temp folder
    public static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }
    public static string PresetDir { get { return Path.Combine(Dir, "Presets"); } }

    static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 16 << 20 }; }
    public static string ToJson(Settings s) { return Json().Serialize(s); }

    public static Settings Parse(string json)
    {
        var s = Json().Deserialize<Settings>(json);
        if (s == null) throw new InvalidDataException("Empty settings file.");
        s.Normalize();
        return s;
    }

    public static Settings Load()
    {
        if (File.Exists(FilePath))
        {
            try { var loaded = Parse(File.ReadAllText(FilePath)); loaded.Migrate(); return loaded; }
            catch (Exception e)
            {
                Log("settings.json unreadable, starting fresh: " + e.Message);
                try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
            }
        }
        var s = new Settings { Items = MigrateV1() ?? Settings.DefaultItems() };
        s.Normalize();
        return s;
    }

    // Version 1 kept pins in settings.ini as "pin=path" lines.
    static List<ItemSpec> MigrateV1()
    {
        string ini = Path.Combine(Dir, "settings.ini");
        if (!File.Exists(ini)) return null;
        try
        {
            var pins = File.ReadAllLines(ini).Where(l => l.StartsWith("pin=")).Select(l => new ItemSpec { Kind = ItemKind.App, Path = l.Substring(4).Trim() }).ToList();
            return pins.Count > 0 ? pins : null;
        }
        catch { return null; }
    }

    public static void Save(Settings s) { WriteAtomic(FilePath, ToJson(s)); }

    // write-then-swap so a crash never leaves a half-written file
    static void WriteAtomic(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, text, Encoding.UTF8);
        if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
    }

    static string PresetFile(string name)
    {
        var clean = new string(name.Trim().Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());
        if (clean.Length == 0) throw new ArgumentException(Loc.T("Give the preset a name."));
        return Path.Combine(PresetDir, clean + ".json");
    }

    public static List<string> CustomPresets()
    {
        if (!Directory.Exists(PresetDir)) return new List<string>();
        return Directory.GetFiles(PresetDir, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList();
    }

    public static void SavePreset(string name, Settings s) { WriteAtomic(PresetFile(name), ToJson(s)); }
    public static Settings LoadPreset(string name) { return Parse(File.ReadAllText(PresetFile(name))); }
    public static void DeletePreset(string name) { File.Delete(PresetFile(name)); }

    public static void RenamePreset(string from, string to)
    {
        string a = PresetFile(from), b = PresetFile(to);
        if (File.Exists(b)) throw new IOException(Loc.F("A preset called “{0}” already exists.", to));
        File.Move(a, b);
    }

    public static void ExportPreset(Settings s, string path) { WriteAtomic(path, ToJson(s)); }

    // Imported files are untrusted: Parse validates and clamps everything before it is saved.
    public static string ImportPreset(string path)
    {
        var s = Parse(File.ReadAllText(path));
        string name = Path.GetFileNameWithoutExtension(path), unique = name;
        for (int i = 2; File.Exists(PresetFile(unique)); i++) unique = name + " " + i;
        SavePreset(unique, s);
        return unique;
    }

    public static void Log(string msg)
    {
        try { Directory.CreateDirectory(Dir); File.AppendAllText(Path.Combine(Dir, "error.log"), DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " " + msg + "\r\n"); }
        catch { }
    }
}

// Use Windows' current-user logon Task Scheduler instead of Explorer's deferred Run queue.
// Keep Run as a compatibility fallback; never replace Explorer or request elevated startup.
static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "LiquidDock";
    const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    static readonly object Gate = new object();
    static string Exe { get { return Process.GetCurrentProcess().MainModule.FileName; } }
    static string LegacyCommand { get { return "\"" + Exe + "\" --startup"; } }

    static string LegacyValue()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k == null ? null : k.GetValue(Name) as string;
    }
    static bool LegacyApproved()
    {
        // Don't automatically migrate a startup entry disabled by the user in Windows Settings.
        using (var k = Registry.CurrentUser.OpenSubKey(ApprovalKey))
        {
            var data = k == null ? null : k.GetValue(Name) as byte[];
            return data == null || data.Length == 0 || data[0] == 2 || data[0] == 6;
        }
    }
    static string TaskName
    {
        get { return Name + "-" + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; }
    }
    static dynamic Folder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        service.Connect();
        return service.GetFolder("\\");
    }
    static bool Missing(System.Runtime.InteropServices.COMException e)
    {
        return e.ErrorCode == unchecked((int)0x80070002) || e.ErrorCode == unchecked((int)0x8004130F);
    }
    static bool ScheduledEnabled()
    {
        dynamic folder = Folder();
        try { return (bool)folder.GetTask(TaskName).Enabled; }
        catch (System.Runtime.InteropServices.COMException e) { if (Missing(e)) return false; throw; }
    }

    static void RegisterTask()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        service.Connect();
        dynamic folder = service.GetFolder("\\");
        dynamic definition = service.NewTask(0);
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        definition.RegistrationInfo.Description = "Start Liquid Dock at this user's Windows sign-in.";
        definition.Principal.UserId = user;
        definition.Principal.LogonType = 3; // Interactive token: no password, no noninteractive session.
        definition.Principal.RunLevel = 0; // Least privilege.
        definition.Settings.Enabled = true;
        definition.Settings.MultipleInstances = 2; // Ignore duplicate instances.
        definition.Settings.RunOnlyIfIdle = false;
        definition.Settings.RunOnlyIfNetworkAvailable = false;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = "PT0S";
        dynamic trigger = definition.Triggers.Create(9); // At logon.
        trigger.UserId = user;
        trigger.Enabled = true;
        trigger.Delay = "PT0S";
        dynamic action = definition.Actions.Create(0); // Execute.
        action.Path = Exe;
        action.Arguments = "--startup";
        action.WorkingDirectory = Path.GetDirectoryName(Exe);
        dynamic registered = folder.RegisterTaskDefinition(TaskName, definition, 6, user, null, 3, null);
        if (!(bool)registered.Enabled) throw new InvalidOperationException("Liquid Dock login task is disabled.");
    }

    static void RemoveTask()
    {
        dynamic folder = Folder();
        try { folder.DeleteTask(TaskName, 0); }
        catch (System.Runtime.InteropServices.COMException e) { if (!Missing(e)) throw; }
    }
    static void SetLegacy(bool enable)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enable) k.SetValue(Name, LegacyCommand);
            else k.DeleteValue(Name, false);
        }
    }
    static void Enable()
    {
        // Retain a quiet, functioning fallback until faster registration succeeds.
        SetLegacy(true);
        try { RegisterTask(); }
        catch (Exception e) { Store.Log("startup: scheduled task unavailable, using Run entry: " + e.Message); return; }
        SetLegacy(false);
    }

    public static bool Enabled
    {
        get
        {
#if EXPERIMENTAL_MANAGED_TRAY
            return false;
#else
            lock (Gate)
            {
                try { if (ScheduledEnabled()) return true; }
                catch { }
                return LegacyValue() != null && LegacyApproved();
            }
#endif
        }
        set
        {
#if !EXPERIMENTAL_MANAGED_TRAY
            lock (Gate)
            {
                if (value) Enable();
                else
                {
                    SetLegacy(false);
                    try { RemoveTask(); }
                    catch (Exception e) { Store.Log("startup: could not remove login task: " + e.Message); }
                }
            }
#endif
        }
    }

    // Only move a legacy entry for THIS executable; a test build must never redirect
    // the user's installed startup. Explicitly disabled Windows entries stay disabled.
    internal static void MigrateLegacy()
    {
        lock (Gate)
        {
            try
            {
                string old = LegacyValue();
                if (!LegacyApproved() || old == null ||
                    (!string.Equals(old, "\"" + Exe + "\"", StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(old, LegacyCommand, StringComparison.OrdinalIgnoreCase)))
                    return;
                Enable();
            }
            catch (Exception e) { Store.Log("startup migration: " + e.Message); }
        }
    }
}
