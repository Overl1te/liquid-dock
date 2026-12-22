// The Control Center: a Liquid Glass panel of quick settings that opens from its dock icon.
// Every control drives real Windows state through Sys; anything this PC can't do is hidden or says why.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

class CcModule
{
    public readonly string Id, Glyph;
    readonly string name, help;
    public string Name { get { return Loc.T(name); } }
    public string Help { get { return Loc.T(help); } }
    public readonly int W, H; // size in grid cells
    public CcModule(string id, string name, string glyph, int w, int h, string help) { Id = id; this.name = name; Glyph = glyph; W = w; H = h; this.help = help; }
}

static class ControlCenter
{
    public const int Cols = 4;

    public static readonly CcModule[] Modules =
    {
        new CcModule("wifi", "Wi-Fi", "", 2, 1, "Turn Wi-Fi on or off. Click the name to see networks and join one."),
        new CcModule("media", "Now Playing", "", 2, 2, "Album art and play / pause / skip for whatever is playing."),
        new CcModule("bluetooth", "Bluetooth", "", 2, 1, "Turn Bluetooth on or off. Click the name to see paired devices."),
        new CcModule("focus", "Focus", "", 2, 1, "Shows whether Do Not Disturb is on. Windows has no public switch for apps, so a click opens its own."),
        new CcModule("darkmode", "Dark Mode", "", 2, 1, "Switches Windows and apps between light and dark."),
        new CcModule("display", "Display", "", 4, 1, "Screen brightness."),
        new CcModule("sound", "Sound", "", 4, 1, "Volume and mute. The button on the right picks the output device."),
        new CcModule("battery", "Battery", "", 2, 1, "Battery level and time left. Click for battery settings."),
        new CcModule("mic", "Microphone", "", 1, 1, "Mutes or unmutes the default microphone."),
        new CcModule("awake", "Keep Awake", "", 1, 1, "Keeps the PC and screen from sleeping until you turn it off or quit Liquid Dock."),
        new CcModule("screenshot", "Screenshot", "", 1, 1, "Opens the Windows screen snip overlay."),
        new CcModule("lock", "Lock", "", 1, 1, "Locks the PC."),
    };

    public static List<string> DefaultControls() { return Modules.Select(m => m.Id).ToList(); }
    public static CcModule Find(string id) { return Modules.FirstOrDefault(m => m.Id == id); }
    public static bool Known(string id) { return Find(id) != null; }

    // Why a control can't work on this PC, or null when it can.
    public static string Unavailable(string id)
    {
        switch (id)
        {
            case "wifi": return Sys.RadiosLoaded && Sys.Wifi == null ? Loc.T("No Wi-Fi adapter found.") : null;
            case "bluetooth": return Sys.RadiosLoaded && Sys.Bluetooth == null ? Loc.T("No Bluetooth adapter found.") : null;
            case "display": return Sys.BrightnessKnown && Sys.Brightness < 0 ? Loc.T("This display's brightness can't be set from Windows.") : null;
            case "sound": return Sys.Volume < 0 ? Loc.T("No speakers or headphones found.") : null;
            case "mic": return Sys.HasMic ? null : Loc.T("No microphone found.");
            case "battery": return Widgets.HasBattery ? null : Loc.T("This PC has no battery.");
            default: return null;
        }
    }

    // Places w×h tiles on a grid `cols` wide, each in the first free spot reading left to right, top to bottom.
    public static List<Point> Pack(IList<Size> sizes, int cols, out int rows)
    {
        var used = new List<bool[]>();
        var at = new List<Point>();
        rows = 0;
        foreach (var s in sizes)
        {
            int w = Math.Max(1, Math.Min(cols, (int)s.Width)), h = Math.Max(1, (int)s.Height);
            for (int y = 0; ; y++)
            {
                int x = 0;
                while (x + w <= cols && !Free(used, x, y, w, h)) x++;
                if (x + w > cols) continue;
                for (int j = y; j < y + h; j++)
                {
                    while (used.Count <= j) used.Add(new bool[cols]);
                    for (int i = x; i < x + w; i++) used[j][i] = true;
                }
                at.Add(new Point(x, y));
                rows = Math.Max(rows, y + h);
                break;
            }
        }
        return at;
    }

    static bool Free(List<bool[]> used, int x, int y, int w, int h)
    {
        for (int j = y; j < y + h && j < used.Count; j++)
            for (int i = x; i < x + w; i++) if (used[j][i]) return false;
        return true;
    }
}

// Real Windows state behind the Control Center. Reads are cheap or cached; slow calls run off the UI thread.
static class Sys
{
    public static event Action Changed = delegate { };
    static readonly HashSet<string> warned = new HashSet<string>();
    static bool started;

    static void Post(Action a) { var app = Application.Current; if (app != null) app.Dispatcher.BeginInvoke(a); }
    static void Raise() { Post(() => Changed()); } // async continuations may resume off the UI thread
    static void Warn(string what, Exception e) { if (warned.Add(what)) Store.Log(what + ": " + e.Message); } // once per kind, polling would flood the log

    public static void Start()
    {
        if (started) return;
        started = true;
        LoadRadios();
        ThreadPool.QueueUserWorkItem(delegate { int b = ReadBrightness(); Post(() => { Brightness = b; BrightnessKnown = true; Changed(); }); });
    }

    // ---------- Wi-Fi and Bluetooth ----------
    public static Radio Wifi, Bluetooth;
    public static bool RadiosLoaded;
    public static string Ssid;
    static WiFiAdapter adapter;
    static bool ssidBusy;

    public static bool WifiOn { get { return Wifi != null && Wifi.State == RadioState.On; } }
    public static bool BtOn { get { return Bluetooth != null && Bluetooth.State == RadioState.On; } }

    static async void LoadRadios()
    {
        try
        {
            if (await Widgets.Await(Radio.RequestAccessAsync()) == RadioAccessStatus.Allowed)
                foreach (var r in await Widgets.Await(Radio.GetRadiosAsync()))
                {
                    if (r.Kind == RadioKind.WiFi && Wifi == null) Wifi = r;
                    else if (r.Kind == RadioKind.Bluetooth && Bluetooth == null) Bluetooth = r;
                    else continue;
                    r.StateChanged += (s, e) => { RefreshSsid(); Raise(); };
                }
        }
        catch (Exception e) { Warn("radios unavailable", e); }
        RadiosLoaded = true;
        RefreshSsid();
        Raise();
    }

    public static async void SetRadio(Radio r, bool on)
    {
        if (r == null) return;
        try
        {
            var s = await Widgets.Await(r.SetStateAsync(on ? RadioState.On : RadioState.Off));
            if (s != RadioAccessStatus.Allowed) Store.Log(r.Kind + " switch refused: " + s);
        }
        catch (Exception e) { Store.Log(r.Kind + " switch failed: " + e.Message); }
        Raise();
    }

    static async Task<WiFiAdapter> Adapter()
    {
        if (adapter == null && await Widgets.Await(WiFiAdapter.RequestAccessAsync()) == WiFiAccessStatus.Allowed)
        {
            var all = await Widgets.Await(WiFiAdapter.FindAllAdaptersAsync());
            if (all.Count > 0) adapter = all[0];
        }
        return adapter;
    }

    public static async void RefreshSsid()
    {
        if (ssidBusy) return;
        ssidBusy = true;
        string s = null;
        try
        {
            var a = WifiOn ? await Adapter() : null;
            var p = a == null ? null : await Widgets.Await(a.NetworkAdapter.GetConnectedProfileAsync());
            if (p != null) s = p.IsWlanConnectionProfile ? p.WlanConnectionProfileDetails.GetConnectedSsid() : p.ProfileName;
        }
        catch (Exception e) { Warn("wi-fi network name", e); }
        ssidBusy = false;
        if (s != Ssid) { Ssid = s; Raise(); }
    }

    // Networks in range, one entry per name: the joined one first, then strongest.
    public static async Task<List<WiFiAvailableNetwork>> Scan()
    {
        var a = await Adapter();
        if (a == null) return null;
        await Widgets.Await(a.ScanAsync());
        return Sorted(a.NetworkReport);
    }

    // The previous scan's results, shown at once while a new scan runs (scans take a few seconds).
    public static List<WiFiAvailableNetwork> LastScan()
    {
        try { return adapter == null ? null : Sorted(adapter.NetworkReport); }
        catch { return null; }
    }

    static List<WiFiAvailableNetwork> Sorted(WiFiNetworkReport report)
    {
        if (report == null) return null;
        return report.AvailableNetworks.Where(n => !string.IsNullOrEmpty(n.Ssid)).GroupBy(n => n.Ssid)
            .Select(g => g.OrderByDescending(n => n.SignalBars).First())
            .OrderByDescending(n => n.Ssid == Ssid).ThenByDescending(n => n.SignalBars).ThenBy(n => n.Ssid).ToList();
    }

    public static bool Secured(WiFiAvailableNetwork n)
    {
        var t = n.SecuritySettings.NetworkAuthenticationType;
        return t != NetworkAuthenticationType.None && t != NetworkAuthenticationType.Open80211;
    }

    // Joins with the saved profile, or with a password; Windows saves it like its own flyout does.
    public static async Task<WiFiConnectionStatus> Join(WiFiAvailableNetwork n, string password)
    {
        try
        {
            var a = await Adapter();
            if (a == null) return WiFiConnectionStatus.UnspecifiedFailure;
            var r = password == null ? await Widgets.Await(a.ConnectAsync(n, WiFiReconnectionKind.Automatic))
                : await Widgets.Await(a.ConnectAsync(n, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password }));
            return r.ConnectionStatus;
        }
        catch (Exception e) { Store.Log("wi-fi join: " + e.Message); return WiFiConnectionStatus.UnspecifiedFailure; }
        finally { RefreshSsid(); }
    }

    public class Device { public string Name; public bool Connected; }

    public static async Task<List<Device>> PairedDevices()
    {
        var r = new List<Device>();
        try
        {
            var props = new[] { "System.Devices.Aep.IsConnected" };
            foreach (var sel in new[] { BluetoothDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
                foreach (var d in await Widgets.Await(DeviceInformation.FindAllAsync(sel, props, DeviceInformationKind.AssociationEndpoint)))
                {
                    object c;
                    d.Properties.TryGetValue("System.Devices.Aep.IsConnected", out c);
                    if (!string.IsNullOrWhiteSpace(d.Name)) r.Add(new Device { Name = d.Name, Connected = c is bool && (bool)c });
                }
        }
        catch (Exception e) { Warn("bluetooth devices", e); }
        return r.GroupBy(d => d.Name).Select(g => g.OrderByDescending(d => d.Connected).First())
            .OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToList();
    }

    // ---------- sound ----------
    public static double Volume = -1; // percent; -1 = no output device
    public static bool Muted, HasMic, MicMuted;
    static IMMDeviceEnumerator devices;

    static IMMDeviceEnumerator Devices()
    {
        if (devices == null) devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
        return devices;
    }

    // flow 0 = output, 1 = input; role 1 = multimedia
    static IAudioEndpointVolume Endpoint(int flow)
    {
        try
        {
            IMMDevice d;
            if (Devices().GetDefaultAudioEndpoint(flow, 1, out d) != 0 || d == null) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            object o;
            d.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o);
            return (IAudioEndpointVolume)o;
        }
        catch (Exception e) { Warn("audio endpoint", e); return null; }
    }

    public static void PollAudio()
    {
        try
        {
            var v = Endpoint(0);
            float level = 0;
            bool m = false, mm = false;
            if (v != null) { v.GetMasterVolumeLevelScalar(out level); v.GetMute(out m); }
            var mic = Endpoint(1);
            if (mic != null) mic.GetMute(out mm);
            Volume = v == null ? -1 : Math.Round(level * 100, 1);
            Muted = m; HasMic = mic != null; MicMuted = mm;
        }
        catch (Exception e) { Warn("audio", e); }
    }

    public static void SetVolume(double pct)
    {
        try
        {
            var v = Endpoint(0);
            if (v == null) return;
            var ctx = Guid.Empty;
            pct = Math.Max(0, Math.Min(100, pct));
            v.SetMasterVolumeLevelScalar((float)(pct / 100), ref ctx);
            if (Muted && pct > 0) { v.SetMute(false, ref ctx); Muted = false; } // like macOS: turning it up unmutes
            Volume = pct;
        }
        catch (Exception e) { Warn("set volume", e); }
    }

    static void Mute(int flow, bool m)
    {
        try { var v = Endpoint(flow); if (v == null) return; var ctx = Guid.Empty; v.SetMute(m, ref ctx); if (flow == 0) Muted = m; else MicMuted = m; }
        catch (Exception e) { Warn("mute", e); }
    }

    public static void SetMuted(bool m) { Mute(0, m); }
    public static void SetMicMuted(bool m) { Mute(1, m); }

    public class AudioOut { public string Id, Name; public bool Default; }

    public static List<AudioOut> Outputs()
    {
        var r = new List<AudioOut>();
        try
        {
            IMMDevice def;
            string defId = null;
            if (Devices().GetDefaultAudioEndpoint(0, 1, out def) == 0 && def != null) def.GetId(out defId);
            IMMDeviceCollection all;
            if (Devices().EnumAudioEndpoints(0, 1 /* DEVICE_STATE_ACTIVE */, out all) != 0) return r;
            int n;
            all.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IMMDevice d;
                string id;
                all.Item(i, out d);
                d.GetId(out id);
                r.Add(new AudioOut { Id = id, Name = FriendlyName(d), Default = id == defId });
            }
        }
        catch (Exception e) { Warn("audio devices", e); }
        return r;
    }

    static string FriendlyName(IMMDevice d)
    {
        IPropertyStore ps;
        d.OpenPropertyStore(0 /* STGM_READ */, out ps);
        var key = new N.PROPERTYKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 }; // PKEY_Device_FriendlyName
        N.PROPVARIANT v;
        ps.GetValue(ref key, out v);
        try { return v.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(v.p) : Loc.T("Speakers"); }
        finally { N.PropVariantClear(ref v); }
    }

    public static bool SetOutput(string id)
    {
        try
        {
            var pc = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")));
            for (int role = 0; role < 3; role++) pc.SetDefaultEndpoint(id, role); // console, multimedia, communications
            return true;
        }
        catch (Exception e) { Store.Log("output switch: " + e.Message); return false; }
    }

    // ---------- brightness (built-in displays, via WMI) ----------
    // shortcut: external monitors need DDC/CI, not done; they report "can't be set" and the control hides
    public static int Brightness = -1;
    public static bool BrightnessKnown;
    static readonly object gate = new object();
    static int pendingBrightness = -1;
    static bool writing, reading;

    static int ReadBrightness()
    {
        try
        {
            using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                foreach (ManagementObject o in s.Get()) using (o) return Convert.ToInt32(o["CurrentBrightness"]);
        }
        catch { } // no WMI brightness provider: desktop monitor
        return -1;
    }

    // Slider drags send many values; only the newest one is written, off the UI thread.
    public static void SetBrightness(int v)
    {
        Brightness = v = Math.Max(0, Math.Min(100, v));
        lock (gate) { pendingBrightness = v; if (writing) return; writing = true; }
        ThreadPool.QueueUserWorkItem(delegate
        {
            while (true)
            {
                int b;
                lock (gate) { b = pendingBrightness; pendingBrightness = -1; if (b < 0) { writing = false; return; } }
                try
                {
                    using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorBrightnessMethods"))
                        foreach (ManagementObject o in s.Get()) using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)b });
                }
                catch (Exception e) { Warn("set brightness", e); }
            }
        });
    }

    public static void PollBrightness()
    {
        if (Brightness < 0 || reading) return;
        lock (gate) if (writing) return;
        reading = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            int b = ReadBrightness();
            Post(() => { reading = false; lock (gate) if (writing) return; if (b >= 0 && b != Brightness) { Brightness = b; Changed(); } });
        });
    }

    // ---------- appearance, notifications, power ----------
    const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool Dark { get { object o = Registry.GetValue(Personalize, "AppsUseLightTheme", 1); return o is int && (int)o == 0; } }

    // The same two values Settings › Personalization › Colors writes, then the broadcast that makes apps and the taskbar repaint.
    public static void SetDark(bool dark)
    {
        Registry.SetValue(Personalize, "AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        Registry.SetValue(Personalize, "SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
        ThreadPool.QueueUserWorkItem(delegate { IntPtr res; N.SendMessageTimeout(new IntPtr(0xFFFF), N.WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", 2 /* SMTO_ABORTIFHUNG */, 300, out res); });
        if (Theme.Refresh()) App.Changed();
    }

    // shortcut: Windows publishes its Do Not Disturb profile in this undocumented notification state (0 = off); if a build changes it, the tile says "Notifications" instead of On/Off
    public static bool? Dnd()
    {
        try
        {
            ulong id = 0x0D83063EA3BF1C75; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
            uint stamp, size = 16;
            var b = new byte[16];
            if (N.NtQueryWnfStateData(ref id, IntPtr.Zero, IntPtr.Zero, out stamp, b, ref size) != 0 || size < 4) return null;
            return BitConverter.ToInt32(b, 0) != 0;
        }
        catch { return null; }
    }

    public static bool Awake;

    // Holds the system and display awake for as long as this (UI) thread asks; quitting releases it.
    public static void SetAwake(bool on)
    {
        Awake = on;
        N.SetThreadExecutionState(on ? 0x80000003u /* CONTINUOUS | SYSTEM | DISPLAY */ : 0x80000000u);
    }
}

// A button that squishes slightly while pressed and springs back.
class Squish : Button
{
    readonly ScaleTransform sc = new ScaleTransform(1, 1);

    public Squish()
    {
        RenderTransform = sc; RenderTransformOrigin = new Point(0.5, 0.5);
        SetResourceReference(StyleProperty, "Plain");
        SetResourceReference(FocusVisualStyleProperty, "CcFocus");
    }

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsPressedChanged(e);
        ControlCenterView.Animate(sc, ScaleTransform.ScaleXProperty, IsPressed ? 0.93 : 1, IsPressed ? 90 : 520, !IsPressed);
        ControlCenterView.Animate(sc, ScaleTransform.ScaleYProperty, IsPressed ? 0.93 : 1, IsPressed ? 90 : 520, !IsPressed);
    }
}

// Control Center slider: a track with a white knob that glides to new values.
// It's a real Slider underneath (no template), so arrow keys and screen readers work.
class CcSlider : Slider
{
    static readonly Size Knob = new Size(32, 22);
    static readonly Brush TrackLight = Frozen(0x2A000000), TrackDark = Frozen(0x38FFFFFF), Fill = Frozen(0xF2FFFFFF), KnobFill = Frozen(0xFFFFFFFF);
    static readonly Brush Shadow1 = Frozen(0x14000000), Shadow2 = Frozen(0x0C000000);
    static readonly Pen KnobPen = new Pen(Frozen(0x18000000), 0.6), FocusLight = new Pen(Frozen(0xFF007AFF), 2), FocusDark = new Pen(Frozen(0xFF0A84FF), 2);
    readonly Animator anim;
    double shown = -1;
    bool dragging, quiet;
    DateTime lastUser;
    public event Action<double> Moved = delegate { };

    static Brush Frozen(uint argb) { var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)); b.Freeze(); return b; }

    public CcSlider()
    {
        OverridesDefaultStyle = true; FocusVisualStyle = null; Focusable = true;
        Minimum = 0; Maximum = 100; SmallChange = 2; LargeChange = 10; Height = 26;
        anim = new Animator(dt => Motion.Ease(ref shown, Value, dt, App.S, 22), InvalidateVisual);
        IsEnabledChanged += delegate { InvalidateVisual(); };
    }

    // Values read back from Windows never fight the user's hand.
    public void Show(double v)
    {
        if (dragging || (DateTime.Now - lastUser).TotalSeconds < 1.5 || Math.Abs(v - Value) < 0.5) return;
        quiet = true; Value = v; quiet = false;
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        if (shown < 0) shown = newValue; // the first value appears in place
        if (!quiet) { lastUser = DateTime.Now; Moved(newValue); }
        anim.Kick();
    }

    double At(double x) { return Minimum + (Maximum - Minimum) * Math.Max(0, Math.Min(1, (x - Knob.Width / 2) / Math.Max(1, ActualWidth - Knob.Width))); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        CaptureMouse();
        dragging = true;
        Value = At(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) Value = At(e.GetPosition(this).X); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (dragging) { dragging = false; ReleaseMouseCapture(); e.Handled = true; } }
    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); dragging = false; }
    protected override void OnMouseWheel(MouseWheelEventArgs e) { if (IsEnabled) { Value += Math.Sign(e.Delta) * SmallChange * 2; e.Handled = true; } }
    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e) { base.OnIsKeyboardFocusedChanged(e); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, th = 6, cy = h / 2;
        if (w < Knob.Width) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the whole strip is clickable
        if (!IsEnabled) dc.PushOpacity(0.4);
        double v = shown < 0 ? Value : shown, f = Math.Max(0, Math.Min(1, (v - Minimum) / (Maximum - Minimum)));
        double kx = f * (w - Knob.Width);
        var track = new Rect(0, cy - th / 2, w, th);
        dc.DrawRoundedRectangle(Theme.Light ? TrackLight : TrackDark, null, track, th / 2, th / 2);
        dc.DrawRoundedRectangle(Fill, null, new Rect(0, track.Y, kx + Knob.Width / 2, th), th / 2, th / 2);
        var k = new Rect(kx, cy - Knob.Height / 2, Knob.Width, Knob.Height);
        double r = k.Height / 2;
        dc.DrawRoundedRectangle(Shadow2, null, new Rect(k.X - 1.5, k.Y + 0.5, k.Width + 3, k.Height + 3), r + 1.5, r + 1.5);
        dc.DrawRoundedRectangle(Shadow1, null, new Rect(k.X - 0.5, k.Y + 0.5, k.Width + 1, k.Height + 1.5), r + 0.5, r + 0.5);
        dc.DrawRoundedRectangle(KnobFill, KnobPen, k, r, r);
        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, Theme.Light ? FocusLight : FocusDark, GlassLook.Inflate(k, 2.5), r + 2.5, r + 2.5);
        if (!IsEnabled) dc.Pop();
    }
}

class ControlCenterView : Grid
{
    const double Cell = 74, Gap = 12;
    public static readonly double FullWidth = ControlCenter.Cols * Cell + (ControlCenter.Cols - 1) * Gap;
    static readonly Brush MusicBg = FrozenGradient(Color.FromRgb(0xFF, 0x5E, 0x7E), Color.FromRgb(0xFA, 0x24, 0x3C));

    readonly Action close;
    readonly Border current = new Border { VerticalAlignment = VerticalAlignment.Top };
    readonly Canvas leaving = new Canvas();
    readonly List<Action> homeRefresh = new List<Action>(), viewRefresh = new List<Action>();
    readonly DispatcherTimer tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    readonly FrameworkElement home;
    List<Action> into; // where builders register their refresh actions

    static Settings S { get { return App.S; } }

    public static PanelStyle PanelLook()
    {
        double k = S.CcScale / 100;
        return new PanelStyle { Radius = S.CcRadius * k, Tint = S.CcOpacity / 100, Padding = new Thickness(14 * k), Fluid = true };
    }

    public ControlCenterView(Action close)
    {
        this.close = close;
        LayoutTransform = new ScaleTransform(S.CcScale / 100, S.CcScale / 100);
        SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        Children.Add(leaving);
        Children.Add(current);
        Sys.Start();
        Sys.PollAudio();
        Widgets.ReadBattery();
        Widgets.WantMedia();
        into = homeRefresh;
        home = Home();
        current.Child = home;
        Refresh();
        Action changed = Refresh;
        Loaded += delegate { Sys.Changed += changed; Widgets.Changed += changed; App.SettingsChanged += changed; tick.Start(); Sys.RefreshSsid(); Sys.PollBrightness(); };
        Unloaded += delegate { Sys.Changed -= changed; Widgets.Changed -= changed; App.SettingsChanged -= changed; tick.Stop(); };
        tick.Tick += delegate { Sys.PollAudio(); Sys.RefreshSsid(); Sys.PollBrightness(); Widgets.ReadBattery(); Refresh(); };
    }

    void Refresh()
    {
        foreach (var r in homeRefresh) r();
        foreach (var r in viewRefresh.ToArray()) r();
    }

    // ---------- navigation: the home grid and one detail view at a time ----------
    public bool InDetail { get { return current.Child != home; } }

    public bool Back()
    {
        if (!InDetail) return false;
        viewRefresh.Clear();
        Show(home, false);
        return true;
    }

    public void Open(string id)
    {
        Func<FrameworkElement> build = id == "wifi" ? (Func<FrameworkElement>)WifiView : id == "bluetooth" ? (Func<FrameworkElement>)BluetoothView : SoundView;
        viewRefresh.Clear();
        into = viewRefresh;
        var v = build();
        into = homeRefresh;
        Show(v, true);
        Refresh();
    }

    void Show(FrameworkElement view, bool forward)
    {
        var old = current.Child as FrameworkElement;
        if (old == view) return;
        bool keyboard = old != null && old.IsKeyboardFocusWithin;
        if (view.Parent == leaving) leaving.Children.Remove(view);
        current.Child = null;
        if (old != null)
        {
            leaving.Children.Add(old); // out of layout, so the panel already springs to the new view's height
            Morph(old, 0, forward ? 0.94 : 1.05, () => { if (old.Parent == leaving) leaving.Children.Remove(old); });
        }
        var sc = Zoom(view);
        view.BeginAnimation(OpacityProperty, null);
        sc.BeginAnimation(ScaleTransform.ScaleXProperty, null); sc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        view.Opacity = 0; sc.ScaleX = sc.ScaleY = forward ? 1.05 : 0.94;
        current.Child = view;
        Morph(view, 1, 1, null);
        if (keyboard) Dispatcher.BeginInvoke(new Action(() => view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))), DispatcherPriority.Input);
    }

    static ScaleTransform Zoom(FrameworkElement el)
    {
        var sc = el.RenderTransform as ScaleTransform;
        if (sc == null) { sc = new ScaleTransform(1, 1); el.RenderTransform = sc; el.RenderTransformOrigin = new Point(0.5, 0); }
        return sc;
    }

    static void Morph(FrameworkElement el, double opacity, double scale, Action done)
    {
        var sc = Zoom(el);
        Animate(el, OpacityProperty, opacity, 260, false, done);
        Animate(sc, ScaleTransform.ScaleXProperty, scale, 260);
        Animate(sc, ScaleTransform.ScaleYProperty, scale, 260);
    }

    public static void Animate(IAnimatable o, DependencyProperty p, double to, double ms, bool springy = false, Action done = null)
    {
        if (!App.S.Animations)
        {
            o.BeginAnimation(p, null);
            ((DependencyObject)o).SetValue(p, to);
            if (done != null) done();
            return;
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms * 100 / Math.Max(25, App.S.Speed)))
        {
            EasingFunction = springy ? (IEasingFunction)new ElasticEase { Oscillations = 1, Springiness = 6, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        if (done != null) a.Completed += delegate { done(); };
        o.BeginAnimation(p, a);
    }

    // ---------- home ----------
    static double Span(int cells) { return cells * Cell + (cells - 1) * Gap; }

    FrameworkElement Home()
    {
        var mods = S.CcControls.Select(ControlCenter.Find).Where(m => m != null && ControlCenter.Unavailable(m.Id) == null).ToList();
        int rows;
        var at = ControlCenter.Pack(mods.Select(m => new Size(m.W, m.H)).ToList(), ControlCenter.Cols, out rows);
        var grid = new Canvas { Width = FullWidth, Height = Math.Max(0, rows * (Cell + Gap) - Gap) };
        for (int i = 0; i < mods.Count; i++)
        {
            var el = Build(mods[i]);
            el.Width = Span(mods[i].W); el.Height = Span(mods[i].H);
            Canvas.SetLeft(el, at[i].X * (Cell + Gap)); Canvas.SetTop(el, at[i].Y * (Cell + Gap));
            grid.Children.Add(el);
        }
        var root = new StackPanel { Width = FullWidth };
        if (mods.Count == 0) root.Children.Add(Hint(Loc.T("No controls are turned on.")));
        root.Children.Add(grid);
        var edit = new Button { Content = Loc.T("Edit Controls…"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, -4), Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
        edit.SetResourceReference(StyleProperty, "Row");
        edit.SetResourceReference(FocusVisualStyleProperty, "CcFocusRow");
        edit.SetResourceReference(Control.ForegroundProperty, "Text2");
        edit.Click += delegate { close(); App.OpenSettings("Control Center"); };
        root.Children.Add(edit);
        return root;
    }

    FrameworkElement Build(CcModule m)
    {
        switch (m.Id)
        {
            case "wifi":
                return Pill(m, () => Sys.WifiOn, () => Sys.Wifi == null ? "…" : !Sys.WifiOn ? Loc.T("Off") : Sys.Ssid ?? Loc.T("Not connected"),
                    () => Sys.SetRadio(Sys.Wifi, !Sys.WifiOn), () => Open("wifi"), () => Sys.WifiOn ? "" : "", true);
            case "bluetooth":
                return Pill(m, () => Sys.BtOn, () => Sys.Bluetooth == null ? "…" : Sys.BtOn ? Loc.T("On") : Loc.T("Off"),
                    () => Sys.SetRadio(Sys.Bluetooth, !Sys.BtOn), () => Open("bluetooth"), null, true);
            case "focus":
                Action notifications = () => { close(); Launch("ms-settings:notifications"); };
                return Pill(m, () => Sys.Dnd() == true, () => { var d = Sys.Dnd(); return d == null ? Loc.T("Notifications") : d.Value ? Loc.T("Do Not Disturb") : Loc.T("Off"); },
                    notifications, null, null, false);
            case "darkmode":
                return Pill(m, () => Sys.Dark, () => Sys.Dark ? Loc.T("On") : Loc.T("Off"), () => Sys.SetDark(!Sys.Dark), null, null, true);
            case "battery":
                Action power = () => { close(); Launch("ms-settings:batterysaver"); };
                return Pill(m, () => false, BatteryText, power, null, BatteryGlyph, false);
            case "display":
                return SliderCard(m, () => "", "", () => Sys.Brightness, v => Sys.SetBrightness((int)Math.Round(v)), null, null);
            case "sound":
                return SliderCard(m, () => Sys.Muted ? "" : "", "", () => Sys.Volume, Sys.SetVolume, () => Sys.SetMuted(!Sys.Muted), () => Open("sound"));
            case "media":
                return MediaCard();
            case "mic":
                return Circle(m.Name, Cell, () => !Sys.MicMuted, () => Sys.SetMicMuted(!Sys.MicMuted), () => Sys.MicMuted ? "" : "", true);
            case "awake":
                return Circle(m.Name, Cell, () => Sys.Awake, () => Sys.SetAwake(!Sys.Awake), () => m.Glyph, true);
            case "screenshot":
                return Circle(m.Name, Cell, () => false, () => { close(); Later(400, () => Launch("ms-screenclip:")); }, () => m.Glyph, false); // after the panel has faded out
            default:
                return Circle(m.Name, Cell, () => false, () => { close(); N.LockWorkStation(); }, () => m.Glyph, false);
        }
    }

    static string BatteryText()
    {
        if (!Widgets.HasBattery) return Loc.T("AC power");
        string s = Widgets.Battery + "%";
        if (Widgets.Charging) return s + (Widgets.Battery >= 100 ? Loc.T(" · Charged") : Loc.T(" · Charging"));
        return Widgets.MinutesLeft > 0 ? s + " · " + Widgets.MinutesLeft / 60 + Loc.T("h ") + Widgets.MinutesLeft % 60 + Loc.T("m") : s;
    }

    static string BatteryGlyph()
    {
        int level = Math.Max(0, Math.Min(10, (int)Math.Round(Widgets.Battery / 10.0)));
        return Widgets.Charging ? "" : level >= 10 ? "" : ((char)(0xE850 + level)).ToString();
    }

    // ---------- building blocks ----------
    // A round control: translucent when off, solid when on. Toggles answer at once and let Windows catch up.
    Squish Circle(string name, double size, Func<bool> on, Action click, Func<string> glyph, bool isToggle)
    {
        double gs = Math.Round(size * 0.34);
        var offGlyph = GlyphText("", gs, "Text");
        var onGlyph = GlyphText("", gs, "CcOnGlyph");
        var hover = Disc("Hover");
        var lit = Layer(Disc("CcOn"), onGlyph);
        hover.Opacity = 0; lit.Opacity = 0;
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(Layer(Disc("CcOff"), offGlyph)); g.Children.Add(hover); g.Children.Add(lit);
        var b = new Squish { Content = g, ToolTip = name };
        AutomationProperties.SetName(b, name);
        Hover(b, hover);
        bool? last = null;
        string lastGlyph = null;
        DateTime hold = DateTime.MinValue;
        Action<bool> show = v =>
        {
            if (last == null) lit.Opacity = v ? 1 : 0; else Animate(lit, OpacityProperty, v ? 1 : 0, 220);
            last = v;
            if (isToggle) AutomationProperties.SetItemStatus(b, v ? Loc.T("On") : Loc.T("Off"));
        };
        b.Click += delegate
        {
            if (isToggle) { show(!(last ?? false)); hold = DateTime.Now.AddSeconds(3); }
            click();
            Refresh();
        };
        into.Add(() =>
        {
            string gl = glyph();
            if (gl != lastGlyph) offGlyph.Text = onGlyph.Text = lastGlyph = gl;
            bool v = on();
            if (v != last && DateTime.Now >= hold) show(v);
        });
        return b;
    }

    // A wide capsule: the circle toggles, the rest opens details (or does the same as the circle).
    FrameworkElement Pill(CcModule m, Func<bool> on, Func<string> sub, Action toggle, Action open, Func<string> glyph, bool isToggle)
    {
        var circle = Circle(m.Name, 46, on, toggle, glyph ?? (() => m.Glyph), isToggle);
        circle.HorizontalAlignment = HorizontalAlignment.Left;
        circle.Margin = new Thickness(11, 0, 0, 0);
        var note = Small("");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(65, 0, open != null ? 22 : 12, 0) };
        text.Children.Add(new TextBlock { Text = m.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(note);
        var g = new Grid { Background = Brushes.Transparent };
        g.Children.Add(text);
        if (open != null)
        {
            var chevron = GlyphText("", 10, "Text3");
            chevron.HorizontalAlignment = HorizontalAlignment.Right;
            chevron.Margin = new Thickness(0, 0, 12, 0);
            g.Children.Add(chevron);
        }
        g.Children.Add(circle);
        var bubble = Bubble(g, Cell / 2);
        var b = new Squish { Content = bubble };
        AutomationProperties.SetName(b, open != null ? Loc.F("{0} details", m.Name) : m.Name);
        b.Click += delegate { (open ?? toggle)(); Refresh(); };
        b.MouseEnter += delegate { bubble.SetResourceReference(Border.BackgroundProperty, "CcTileHover"); };
        b.MouseLeave += delegate { bubble.SetResourceReference(Border.BackgroundProperty, "CcTile"); };
        string last = null;
        into.Add(() => { string s = sub(); if (s != last) { note.Text = last = s; b.ToolTip = m.Name + ": " + s; } });
        return b;
    }

    FrameworkElement SliderCard(CcModule m, Func<string> low, string high, Func<double> get, Action<double> set, Action lowClick, Action open)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        stack.Children.Add(new TextBlock { Text = m.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 1) });
        stack.Children.Add(SliderRow(m.Name, low, high, get, set, lowClick, open));
        return Bubble(stack, 24);
    }

    FrameworkElement SliderRow(string name, Func<string> low, string high, Func<double> get, Action<double> set, Action lowClick, Action open)
    {
        var slider = new CcSlider { Margin = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetName(slider, name);
        slider.Moved += v => set(v);
        TextBlock lowGlyph;
        FrameworkElement lowEl = lowClick != null ? (FrameworkElement)GlyphButton("", 28, Loc.T("Mute"), lowClick, out lowGlyph) : (lowGlyph = GlyphText("", 13, "Text2"));
        if (lowClick == null) lowGlyph.Width = 22;
        var row = new Grid();
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var highGlyph = GlyphText(high, 16, "Text2");
        highGlyph.Width = 24;
        Grid.SetColumn(slider, 1); Grid.SetColumn(highGlyph, 2);
        row.Children.Add(lowEl); row.Children.Add(slider); row.Children.Add(highGlyph);
        if (open != null)
        {
            TextBlock ignore;
            var more = GlyphButton("", 28, Loc.T("Output device"), open, out ignore);
            ((Grid)more.Content).Children.Insert(0, Disc("CcOff"));
            more.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(more, 3);
            row.Children.Add(more);
        }
        bool? light = null;
        into.Add(() =>
        {
            double v = get();
            slider.IsEnabled = v >= 0;
            if (v >= 0) slider.Show(v);
            lowGlyph.Text = low();
            if (light != Theme.Light) { light = Theme.Light; slider.InvalidateVisual(); }
        });
        return row;
    }

    FrameworkElement MediaCard()
    {
        var art = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Left };
        var note = GlyphText("", 24, null);
        note.Foreground = Brushes.White;
        art.Child = note;
        var title = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 9, 0, 0) };
        var artist = Small("");
        TextBlock playGlyph, ignore;
        var play = GlyphButton("", 36, Loc.T("Play"), Widgets.PlayPause, out playGlyph);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        controls.Children.Add(GlyphButton("", 32, Loc.T("Previous"), Widgets.Previous, out ignore));
        controls.Children.Add(play);
        controls.Children.Add(GlyphButton("", 32, Loc.T("Next"), Widgets.Next, out ignore));
        var g = new Grid { Margin = new Thickness(14, 10, 14, 6) };
        var timeline = PanelContent.Timeline();
        title.Margin = new Thickness(0, 3, 0, 0);
        for (int i = 0; i < 5; i++) g.RowDefinitions.Add(new RowDefinition { Height = i < 4 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(title, 1); Grid.SetRow(artist, 2); Grid.SetRow(timeline, 3); Grid.SetRow(controls, 4);
        g.Children.Add(art); g.Children.Add(title); g.Children.Add(artist); g.Children.Add(timeline); g.Children.Add(controls);
        ImageSource shownArt = null;
        bool first = true;
        into.Add(() =>
        {
            if (first || Widgets.Art != shownArt)
            {
                first = false;
                shownArt = Widgets.Art;
                art.Background = shownArt != null ? new ImageBrush(shownArt) { Stretch = Stretch.UniformToFill } : MusicBg;
                note.Visibility = shownArt == null ? Visibility.Visible : Visibility.Collapsed;
            }
            title.Text = Widgets.HasMedia ? Widgets.Title : Loc.T("Not Playing");
            artist.Text = Widgets.HasMedia ? Widgets.Artist ?? "" : "";
            playGlyph.Text = Widgets.Playing ? "" : "";
            AutomationProperties.SetName(play, Widgets.Playing ? Loc.T("Pause") : Loc.T("Play"));
            controls.IsEnabled = Widgets.HasMedia;
        });
        return Bubble(g, 26);
    }

    // ---------- detail views ----------
    FrameworkElement Detail(string title, FrameworkElement right, UIElement body, string more, string uri)
    {
        var root = new StackPanel { Width = FullWidth };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        TextBlock ignore;
        head.Children.Add(GlyphButton("", 32, Loc.T("Back"), () => Back(), out ignore));
        var t = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(t, 1);
        head.Children.Add(t);
        if (right != null) { right.VerticalAlignment = VerticalAlignment.Center; right.Margin = new Thickness(0, 0, 4, 0); Grid.SetColumn(right, 2); head.Children.Add(right); }
        root.Children.Add(head);
        root.Children.Add(Sep());
        root.Children.Add(body);
        root.Children.Add(Sep());
        TextBlock sub;
        var link = RowButton(null, more + "…", out sub);
        link.Click += delegate { close(); Launch(uri); };
        root.Children.Add(link);
        return root;
    }

    ToggleButton Switch(string name, Func<bool> get, Action<bool> set)
    {
        var t = new ToggleButton { IsChecked = get() };
        t.SetResourceReference(StyleProperty, "Switch");
        t.SetResourceReference(FocusVisualStyleProperty, "CcFocus");
        AutomationProperties.SetName(t, name);
        bool sync = false;
        DateTime hold = DateTime.MinValue;
        RoutedEventHandler h = delegate { if (sync) return; hold = DateTime.Now.AddSeconds(3); set(t.IsChecked == true); };
        t.Checked += h; t.Unchecked += h;
        into.Add(() =>
        {
            bool v = get();
            if (DateTime.Now < hold || t.IsChecked == v) return;
            sync = true; t.IsChecked = v; sync = false;
        });
        return t;
    }

    FrameworkElement WifiView()
    {
        var list = new StackPanel();
        string shown = null;
        int scans = 0;
        Action scan = null;
        // a row that is joining or asking for a password must not be rebuilt under the user
        Func<bool> busy = () => list.Children.OfType<StackPanel>().Any(b => !b.Children[0].IsEnabled || b.Children[1].Visibility == Visibility.Visible);
        scan = async () =>
        {
            int id = ++scans;
            list.Children.Clear();
            if (!Sys.WifiOn) { list.Children.Add(Hint(Sys.Wifi == null ? Loc.T("No Wi-Fi adapter found.") : Loc.T("Wi-Fi is turned off."))); return; }
            var last = Sys.LastScan();
            if (last != null && last.Count > 0) foreach (var n in last) list.Children.Add(NetworkRow(n, scan));
            else list.Children.Add(Hint(Loc.T("Looking for networks…")));
            List<WiFiAvailableNetwork> nets = null;
            try { nets = await Sys.Scan(); }
            catch (Exception e) { Store.Log("wi-fi scan: " + e.Message); }
            if (id != scans || busy() || (nets == null && last != null && last.Count > 0)) return;
            list.Children.Clear();
            if (nets == null || nets.Count == 0) { list.Children.Add(Hint(Loc.T("No networks found. Windows needs Location turned on (Settings › Privacy & security › Location) to list Wi-Fi networks."))); return; }
            foreach (var n in nets) list.Children.Add(NetworkRow(n, scan));
        };
        into.Add(() => { string s = Sys.Wifi == null ? "none" : Sys.WifiOn ? "on" : "off"; if (s != shown) { shown = s; scan(); } });
        return Detail("Wi-Fi", Switch("Wi-Fi", () => Sys.WifiOn, on => Sys.SetRadio(Sys.Wifi, on)), Scroll(list), Loc.T("Wi-Fi Settings"), "ms-settings:network-wifi");
    }

    static string Bars(int bars) { return bars >= 4 ? "" : bars == 3 ? "" : bars == 2 ? "" : ""; }

    static string Explain(WiFiConnectionStatus s)
    {
        switch (s)
        {
            case WiFiConnectionStatus.AccessRevoked: return Loc.T("Windows blocked access to Wi-Fi.");
            case WiFiConnectionStatus.NetworkNotAvailable: return Loc.T("The network is out of range.");
            case WiFiConnectionStatus.Timeout: return Loc.T("The network didn't answer in time.");
            case WiFiConnectionStatus.UnsupportedAuthenticationProtocol: return Loc.T("Join this network from Wi-Fi Settings.");
            default: return Loc.T("Couldn't join this network.");
        }
    }

    FrameworkElement NetworkRow(WiFiAvailableNetwork n, Action rescan)
    {
        bool joined = n.Ssid == Sys.Ssid, secure = Sys.Secured(n);
        var trail = new StackPanel { Orientation = Orientation.Horizontal };
        if (secure) trail.Children.Add(GlyphText("", 11, "Text2"));
        if (joined) { var c = GlyphText("", 13, "Accent"); c.Margin = new Thickness(8, 0, 0, 0); trail.Children.Add(c); }
        TextBlock sub;
        var row = RowButton(Bars(n.SignalBars), n.Ssid, out sub, trail);
        if (joined) { sub.Text = Loc.T("Connected"); sub.Visibility = Visibility.Visible; }
        var pw = new PasswordBox();
        AutomationProperties.SetName(pw, Loc.T("Password for ") + n.Ssid);
        var join = new Button { Content = Loc.T("Join"), Margin = new Thickness(8, 0, 0, 0) };
        join.SetResourceReference(StyleProperty, "AccentButton");
        var ask = new Grid { Margin = new Thickness(40, 2, 8, 8), Visibility = Visibility.Collapsed };
        ask.ColumnDefinitions.Add(new ColumnDefinition());
        ask.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(join, 1);
        ask.Children.Add(pw); ask.Children.Add(join);
        Action<string> go = async password =>
        {
            row.IsEnabled = join.IsEnabled = false;
            sub.Text = Loc.T("Connecting…"); sub.Visibility = Visibility.Visible;
            var r = await Sys.Join(n, password);
            row.IsEnabled = join.IsEnabled = true;
            if (r == WiFiConnectionStatus.Success) { ask.Visibility = Visibility.Collapsed; sub.Text = Loc.T("Connected"); Later(1200, rescan); return; }
            bool needKey = secure && (r == WiFiConnectionStatus.InvalidCredential || (password == null && r == WiFiConnectionStatus.UnspecifiedFailure));
            sub.Text = needKey ? (password == null ? Loc.T("Enter the password to join.") : Loc.T("That password didn't work.")) : Explain(r);
            if (needKey) { ask.Visibility = Visibility.Visible; pw.Focus(); pw.SelectAll(); }
        };
        row.Click += delegate { if (!joined) go(null); };
        join.Click += delegate { if (pw.Password.Length > 0) go(pw.Password); };
        pw.KeyDown += (s, e) => { if (e.Key == Key.Enter && pw.Password.Length > 0) { go(pw.Password); e.Handled = true; } };
        var box = new StackPanel();
        box.Children.Add(row); box.Children.Add(ask);
        return box;
    }

    FrameworkElement BluetoothView()
    {
        var list = new StackPanel();
        string shown = null;
        int fills = 0;
        Action fill = async () =>
        {
            int id = ++fills;
            list.Children.Clear();
            if (Sys.Bluetooth == null) { list.Children.Add(Hint(Sys.RadiosLoaded ? Loc.T("No Bluetooth adapter found.") : "…")); return; }
            if (!Sys.BtOn) { list.Children.Add(Hint(Loc.T("Bluetooth is turned off."))); return; }
            var devs = await Sys.PairedDevices();
            if (id != fills) return;
            if (devs.Count == 0) { list.Children.Add(Hint(Loc.T("No paired devices yet. Pair one in Bluetooth settings."))); return; }
            foreach (var d in devs)
            {
                TextBlock sub;
                var row = RowButton("", d.Name, out sub);
                sub.Text = d.Connected ? Loc.T("Connected") : Loc.T("Not connected");
                sub.Visibility = Visibility.Visible;
                row.ToolTip = Loc.T("Connect or disconnect it in Bluetooth settings");
                row.Click += delegate { close(); Launch("ms-settings:bluetooth"); };
                list.Children.Add(row);
            }
        };
        into.Add(() => { string s = Sys.Bluetooth == null ? (Sys.RadiosLoaded ? "none" : "loading") : Sys.BtOn ? "on" : "off"; if (s != shown) { shown = s; fill(); } });
        return Detail("Bluetooth", Switch("Bluetooth", () => Sys.BtOn, on => Sys.SetRadio(Sys.Bluetooth, on)), Scroll(list), Loc.T("Bluetooth Settings"), "ms-settings:bluetooth");
    }

    FrameworkElement SoundView()
    {
        var body = new StackPanel();
        var volume = SliderRow(Loc.T("Volume"), () => Sys.Muted ? "" : "", "", () => Sys.Volume, Sys.SetVolume, () => Sys.SetMuted(!Sys.Muted), null);
        volume.Margin = new Thickness(0, 4, 4, 4);
        body.Children.Add(volume);
        body.Children.Add(Label(Loc.T("Output")));
        var list = new StackPanel();
        string shown = null;
        into.Add(() =>
        {
            var outs = Sys.Outputs();
            string sig = string.Join("|", outs.Select(o => o.Id + o.Default));
            if (sig == shown) return;
            shown = sig;
            list.Children.Clear();
            if (outs.Count == 0) list.Children.Add(Hint(Loc.T("No speakers or headphones found.")));
            foreach (var o in outs)
            {
                var id = o.Id;
                TextBlock sub;
                var row = RowButton("", o.Name, out sub, o.Default ? GlyphText("", 13, "Accent") : null);
                if (o.Default) AutomationProperties.SetItemStatus(row, Loc.T("Selected"));
                row.Click += delegate { if (!Sys.SetOutput(id)) Store.Log("couldn't switch output"); Refresh(); };
                list.Children.Add(row);
            }
        });
        body.Children.Add(Scroll(list));
        return Detail(Loc.T("Sound"), null, body, Loc.T("Sound Settings"), "ms-settings:sound");
    }

    // ---------- small pieces ----------
    static Border Bubble(UIElement child, double radius)
    {
        var b = new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "CcTile");
        b.SetResourceReference(Border.BorderBrushProperty, "CcRim");
        return b;
    }

    static Ellipse Disc(string brush) { var e = new Ellipse(); e.SetResourceReference(Shape.FillProperty, brush); return e; }
    static Grid Layer(params UIElement[] els) { var g = new Grid(); foreach (var e in els) g.Children.Add(e); return g; }

    static TextBlock GlyphText(string glyph, double size, string brush)
    {
        var t = new TextBlock { Text = glyph, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        if (brush != null) t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    static void Hover(UIElement b, UIElement layer)
    {
        b.MouseEnter += delegate { Animate(layer, OpacityProperty, 1, 120); };
        b.MouseLeave += delegate { Animate(layer, OpacityProperty, 0, 220); };
    }

    static Squish GlyphButton(string glyph, double size, string tip, Action click, out TextBlock text)
    {
        var hover = Disc("Hover");
        hover.Opacity = 0;
        text = GlyphText(glyph, Math.Round(size * 0.44), "Text");
        var g = new Grid { Width = size, Height = size, Background = Brushes.Transparent };
        g.Children.Add(hover); g.Children.Add(text);
        var b = new Squish { Content = g, ToolTip = tip };
        AutomationProperties.SetName(b, tip);
        Hover(b, hover);
        b.Click += delegate { click(); };
        return b;
    }

    static Button RowButton(string glyph, string text, out TextBlock sub, FrameworkElement trailing = null)
    {
        var g = new Grid();
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        if (glyph != null) { var gt = GlyphText(glyph, 15, "Text"); gt.Width = 22; gt.Margin = new Thickness(0, 0, 10, 0); g.Children.Add(gt); }
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = text, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        sub = Small("");
        sub.Visibility = Visibility.Collapsed;
        stack.Children.Add(sub);
        Grid.SetColumn(stack, 1);
        g.Children.Add(stack);
        if (trailing != null) { trailing.VerticalAlignment = VerticalAlignment.Center; trailing.Margin = new Thickness(8, 0, 2, 0); Grid.SetColumn(trailing, 2); g.Children.Add(trailing); }
        var b = new Button { Content = g };
        b.SetResourceReference(StyleProperty, "Row");
        b.SetResourceReference(FocusVisualStyleProperty, "CcFocusRow");
        AutomationProperties.SetName(b, text);
        return b;
    }

    static TextBlock Small(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        return t;
    }

    static TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 10) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        return t;
    }

    static TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 8, 0, 2) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Text2");
        return t;
    }

    static Border Sep()
    {
        var b = new Border { Height = 1, Margin = new Thickness(2, 6, 2, 6) };
        b.SetResourceReference(Border.BackgroundProperty, "Sep");
        return b;
    }

    static ScrollViewer Scroll(UIElement content)
    {
        return new ScrollViewer { Content = content, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    }

    static Brush FrozenGradient(Color a, Color b) { var g = new LinearGradientBrush(a, b, 90); g.Freeze(); return g; }

    static void Later(int ms, Action a)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += delegate { t.Stop(); a(); };
        t.Start();
    }

    static void Launch(string uri)
    {
        try { Shell.Launch(uri); }
        catch (Exception e) { Store.Log("open " + uri + ": " + e.Message); }
    }
}
