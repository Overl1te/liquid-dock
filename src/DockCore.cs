// The dock itself, independent of any window: items, layout, animation, drawing and pointer editing.
// The real dock window and the live preview in Settings each own one.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

public class DockItem
{
    public ItemKind Kind;
    public ItemSpec Spec;                     // null for running-only apps and the automatic separator
    public string Path, AutoName;
    public ImageSource Icon;
    public List<ImageSource> Children = new List<ImageSource>();
    public bool Removing;
    public readonly HashSet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public readonly List<IntPtr> Windows = new List<IntPtr>();
    public Anim Presence, Scale = new Anim(1), Gap, Lift;
    public double Bounce = -1, C, Sz;

    public bool Pinned { get { return Spec != null; } }
    public bool IsTile { get { return Kind != ItemKind.Divider && Kind != ItemKind.AutoSep; } }
    public bool Running { get { return Windows.Count > 0; } }
    public string Name
    {
        get
        {
            if (Spec != null && !string.IsNullOrWhiteSpace(Spec.Name)) return Spec.Name;
            if (Kind == ItemKind.App && Keys.Contains(Apps.SettingsApplicationPath)) return Loc.T("Liquid Dock Settings");
            return AutoName;
        }
    }

    public static DockItem ForSpec(ItemSpec s) { var d = new DockItem { Spec = s, Kind = s.Kind, Presence = new Anim(0) }; d.Presence.T = 1; d.Refresh(); return d; }

    public static DockItem ForApp(string path)
    {
        var d = new DockItem { Kind = ItemKind.App, Path = path };
        d.Presence.T = 1;
        d.Load();
        return d;
    }

    public void Refresh()
    {
        if (Spec == null) return;
        if (Path != Spec.Path) { Path = Spec.Path; if (Kind == ItemKind.App) Load(); }
        switch (Kind)
        {
            case ItemKind.Folder:
                AutoName = Loc.T("Folder");
                Children = (Spec.Children ?? new List<ItemSpec>()).Take(9).Select(c => Shell.Icon(c.Path)).ToList();
                break;
            case ItemKind.Clock: AutoName = Loc.T("Clock"); break;
            case ItemKind.Battery: AutoName = Loc.T("Battery"); break;
            case ItemKind.Media: AutoName = Loc.T("Now Playing"); break;
            case ItemKind.ControlCenter: AutoName = Loc.T("Control Center"); break;
            case ItemKind.SystemTray: AutoName = Loc.T("System tray"); break;
            case ItemKind.Notifications: AutoName = Loc.T("Notification Center"); break;
            case ItemKind.Launcher: AutoName = Loc.T("Applications"); break;
            case ItemKind.Divider: AutoName = Loc.T("Divider"); break;
        }
    }

    void Load()
    {
        AutoName = Shell.DisplayName(Path);
        Icon = Shell.Icon(Path);
        Keys.Clear();
        Keys.Add(Path.Trim().TrimEnd('\\'));
        if (Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string t = Shell.LinkTarget(Path);
            if (!string.IsNullOrEmpty(t)) Keys.Add(t);
        }
    }
}

class DockCore
{
    public readonly Settings S;
    public readonly List<DockItem> Items = new List<DockItem>();
    readonly DockItem autoSep = new DockItem { Kind = ItemKind.AutoSep };

    // viewport and placement (DIPs)
    public double W = 900, H = 160, Dpi = 1;
    public Edge Edge = Edge.Bottom;
    public Align Align = Align.Center;
    public bool Light = true, Blur = true, Interactive = true, RevealStrip, DrawDragged;

    // live state
    public Anim Hide = new Anim(0);
    public double LabelA, MouseU, MouseV;
    public bool Hovering, MenuOpen, RemoveMode;
    public DockItem HoverItem, DragItem, FolderTarget;
    public Point DragUV;
    public List<AppGroup> Groups = new List<AppGroup>();
    public bool Dragging { get { return mode == Mode.Move; } }
    public bool Busy { get { return mode != Mode.None || pressed; } }

    enum Mode { None, Move, ResizeIcons, ResizeWidth }
    Mode mode;
    bool pressed;
    DockItem pressItem;
    int pressEnd;
    double pressU, pressV, resizeStart;

    // metrics (DIPs), recomputed by Metrics()
    public double Unit = 1, Size, Spacing, PadX, PadY, Thick, Radius, EdgeOff, MinLen;
    public double U0, U1;
    public Rect GlassRect, ShownGlassRect;
    public double GlassAlpha = 1;

    // host hooks
    public Action Kick = delegate { }, Changed = delegate { }, LayoutChanged = delegate { };
    public Action<DockItem> DragBegan = delegate { };
    public Action<DockItem, double, double, bool> DragMoved = delegate { };
    public Action<bool> DragEnded = delegate { };

    static readonly Typeface Face = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface FaceBold = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public DockCore(Settings s) { S = s; Items.Add(autoSep); }

    public bool Vertical { get { return Edge == Edge.Left || Edge == Edge.Right; } }
    public double Peak { get { return S.Magnify ? S.Magnification / 100 : 1; } }
    double AlongLen { get { return Vertical ? H : W; } }

    public static double Magnify(double d, double peak, double range) { return d >= range ? 1 : 1 + (peak - 1) * (1 + Math.Cos(Math.PI * d / range)) / 2; }
    static double Clamp01(double x) { return Math.Max(0, Math.Min(1, x)); }

    // ---------- items ----------
    // S.Items is the source of truth; this reconciles the visible items with it, keeping animation state.
    public void SyncSpecs()
    {
        var pinned = new List<DockItem>();
        foreach (var sp in S.Items)
        {
            var d = Items.FirstOrDefault(i => i.Spec == sp && !i.Removing);
            if (d == null) d = DockItem.ForSpec(sp); else d.Refresh();
            pinned.Add(d);
        }
        var result = new List<DockItem>(pinned);
        for (int i = 0; i < Items.Count; i++)
        {
            var d = Items[i];
            if (d.Spec == null || pinned.Contains(d)) continue;
            if (!d.Removing) { d.Removing = true; d.Presence.T = 0; }
            result.Insert(Math.Min(i, result.Count), d); // shrink away where it was
        }
        result.AddRange(Items.Where(i => i.Spec == null));
        Items.Clear();
        Items.AddRange(result);
        Match();
        Kick();
    }

    public void SnapAll() { foreach (var it in Items) { it.Presence.Snap(); it.Scale.Snap(); it.Gap.Snap(); } }

    public void SetRunning(List<AppGroup> groups) { Groups = groups ?? new List<AppGroup>(); Match(); }

    string Signature()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var it in Items) sb.Append(it.Path).Append(it.Windows.Count).Append(it.Removing ? 'x' : ' ');
        return sb.ToString();
    }

    void Match()
    {
        string before = Signature();
        foreach (var it in Items) it.Windows.Clear();
        bool added = false;
        foreach (var g in Groups)
        {
            var it = Items.FirstOrDefault(i => i.Kind == ItemKind.App && i.Spec != null && !i.Removing && i.Keys.Overlaps(g.Keys))
                  ?? Items.FirstOrDefault(i => i.Kind == ItemKind.App && i.Spec == null && !i.Removing && string.Equals(i.Path, g.Path, StringComparison.OrdinalIgnoreCase));
            if (it == null)
            {
                it = DockItem.ForApp(g.Path);
                it.Keys.UnionWith(g.Keys);
                Items.Add(it);
                added = true;
            }
            it.Windows.AddRange(g.Windows);
        }
        foreach (var it in Items)
            if (it.Kind == ItemKind.App && it.Spec == null && !it.Removing && !it.Running && it != DragItem) { it.Removing = true; it.Presence.T = 0; }
        if (added) LayoutChanged();
        if (Signature() != before) Kick();
    }

    public string LabelFor(DockItem it)
    {
        switch (it.Kind)
        {
            case ItemKind.Clock: return DateTime.Now.ToString("t", Loc.Culture) + "  ·  " + DateTime.Now.ToString("dddd, d MMMM", Loc.Culture);
            case ItemKind.Battery:
                return !Widgets.HasBattery ? Loc.T("Plugged in (no battery)")
                    : Loc.T("Battery ") + Widgets.Battery + "%" + (Widgets.Charging ? Loc.T("  ·  Charging") : Widgets.MinutesLeft > 0 ? "  ·  " + Widgets.MinutesLeft / 60 + Loc.T(" h ") + Widgets.MinutesLeft % 60 + Loc.T(" min left") : "");
            case ItemKind.Media:
                return !Widgets.HasMedia ? Loc.T("Nothing playing") : (Widgets.Title ?? "") + (string.IsNullOrEmpty(Widgets.Artist) ? "" : "  —  " + Widgets.Artist);
            case ItemKind.Folder: return it.Name + "  ·  " + (it.Spec.Children == null ? 0 : it.Spec.Children.Count) + Loc.T(" items");
            default: return it.Name ?? "";
        }
    }

    // ---------- metrics & layout ----------
    public void Metrics(double maxAlong)
    {
        Unit = S.Scale / 100;
        Calc();
        double need = BaseLength(), room = maxAlong - 2 * EdgeOff - 8;
        if (need > room && need > 0) { Unit *= Math.Max(0.25, room / need); Calc(); } // shrink to fit, like macOS
    }

    void Calc()
    {
        Size = S.IconSize * Unit; Spacing = S.Spacing * Unit; PadX = S.PaddingX * Unit; PadY = S.PaddingY * Unit;
        EdgeOff = S.EdgeOffset * Unit; MinLen = S.MinLength * Unit;
        Thick = Size + 2 * PadY;
        Radius = Math.Min(S.CornerRadius * Unit, Thick / 2);
    }

    double Slot(DockItem it, bool scaled)
    {
        if (it.Kind == ItemKind.Divider) return it.Spec.Width * Unit;
        if (it.Kind == ItemKind.AutoSep) return Spacing + 12 * Unit;
        return Size * (scaled ? Math.Max(0, it.Scale.X) : 1) + Spacing;
    }

    public double BaseLength()
    {
        double content = 0;
        foreach (var it in Items)
            if (!it.Removing && (it.Kind != ItemKind.AutoSep || it.Presence.T > 0)) content += Slot(it, false);
        return Math.Max(content + 2 * PadX - Spacing, Math.Max(MinLen, Thick));
    }

    // Window extent needed: room for magnified icons, bounce and labels.
    public Size Extent(double maxAlong)
    {
        Metrics(maxAlong);
        double along = BaseLength() + Size * (Peak - 1) * S.WaveWidth * 1.15 + Size * 2.5 + 2 * EdgeOff + 160;
        double cross = EdgeOff + PadY + Size * Math.Max(Peak, 1.5) + S.Lift * Unit + (Vertical ? 240 : 48);
        return new Size(Math.Min(maxAlong, Math.Ceiling(along)), Math.Ceiling(cross));
    }

    public double ReserveThickness { get { return EdgeOff + Thick + 2; } }

    // Centres of every item along the dock, plus where the glass starts and ends.
    public double[] Layout(bool scaled, bool gaps, out double u0, out double u1)
    {
        var cs = new double[Items.Count];
        double content = 0;
        foreach (var it in Items) content += Slot(it, scaled) * Clamp01(it.Presence.X) + (gaps ? Math.Max(0, it.Gap.X) * (Size + Spacing) : 0);
        double total = Math.Max(content + 2 * PadX - Spacing, Math.Max(MinLen, Thick));
        u0 = Align == Align.Start ? EdgeOff : Align == Align.End ? AlongLen - EdgeOff - total : (AlongLen - total) / 2;
        u1 = u0 + total;
        double cur = u0 + (total - content) / 2;
        for (int i = 0; i < Items.Count; i++)
        {
            if (gaps) cur += Math.Max(0, Items[i].Gap.X) * (Size + Spacing);
            double w = Slot(Items[i], scaled) * Clamp01(Items[i].Presence.X);
            cs[i] = cur + w / 2;
            cur += w;
        }
        return cs;
    }

    // u runs along the dock, v away from the screen edge.
    public Rect MapRect(double u0, double v0, double u1, double v1)
    {
        double du = Math.Max(0, u1 - u0), dv = Math.Max(0, v1 - v0);
        switch (Edge)
        {
            case Edge.Left: return new Rect(v0, u0, dv, du);
            case Edge.Right: return new Rect(W - v1, u0, dv, du);
            case Edge.Top: return new Rect(u0, v0, du, dv);
            default: return new Rect(u0, H - v1, du, dv);
        }
    }

    public Point MapPoint(double u, double v)
    {
        switch (Edge)
        {
            case Edge.Left: return new Point(v, u);
            case Edge.Right: return new Point(W - v, u);
            case Edge.Top: return new Point(u, v);
            default: return new Point(u, H - v);
        }
    }

    public void ToUV(Point p, out double u, out double v)
    {
        switch (Edge)
        {
            case Edge.Left: u = p.Y; v = p.X; break;
            case Edge.Right: u = p.Y; v = W - p.X; break;
            case Edge.Top: u = p.X; v = p.Y; break;
            default: u = p.X; v = H - p.Y; break;
        }
    }

    public bool PickerOpen;

    public Rect PickerAnchorRect(DockItem it)
    {
        // Reserve the tip of the raised icon even if the hover spring is still moving.
        double v = EdgeOff + PadY;
        double raised = Size * Math.Max(Peak, it.Scale.X) + Math.Max(0, Math.Max(S.Lift * Unit, it.Lift.X));
        return MapRect(it.C - Size / 2, v, it.C + Size / 2, v + raised);
    }

    public Rect ItemRect(DockItem it)
    {
        double v = EdgeOff + PadY;
        return MapRect(it.C - Size / 2, v, it.C + Size / 2, v + Size);
    }

    // ---------- animation ----------
    public bool Step(double dt)
    {
        bool busy = false;
        autoSep.Presence.T = Items.Any(i => i.Kind == ItemKind.App && i.Spec == null && !i.Removing) ? 1 : 0;
        bool active = Hovering && !Dragging && !MenuOpen;
        double a, b, peak = Peak;
        double[] baseC = active && peak > 1.001 ? Layout(false, true, out a, out b) : null;
        for (int i = 0; i < Items.Count; i++)
        {
            var it = Items[i];
            it.Scale.T = baseC != null && it.IsTile ? Magnify(Math.Abs(MouseU - baseC[i]) / (Size + Spacing), peak, S.WaveWidth) : 1;
            it.Lift.T = active && it == HoverItem ? S.Lift * Unit : 0;
            busy |= Motion.Run(ref it.Scale, dt, S);
            busy |= Motion.Run(ref it.Presence, dt, S);
            busy |= Motion.Run(ref it.Gap, dt, S);
            busy |= Motion.Run(ref it.Lift, dt, S);
            if (it.Bounce >= 0)
            {
                it.Bounce += dt * S.Speed / 100;
                if (it.Bounce > 1.2 || !S.Animations || !S.Bounce) it.Bounce = -1;
                busy = true;
            }
        }
        busy |= Motion.Run(ref Hide, dt, S);
        busy |= Motion.Ease(ref LabelA, active && HoverItem != null && S.Labels ? 1 : 0, dt, S, 22);
        if (Items.RemoveAll(it => it.Removing && it.Presence.T == 0 && Math.Abs(it.Presence.X) < 0.01 && Math.Abs(it.Presence.V) < 0.05) > 0) LayoutChanged();
        return busy;
    }

    // ---------- drawing ----------
    class Ink { public Brush Dot, Hit, LabelBg, LabelFg, Placeholder, Folder, Accent; public Pen Sep, LabelPen, FolderPen, Ring; }
    static Ink inkLight, inkDark;

    static Ink GetInk(bool light)
    {
        var k = light ? inkLight : inkDark;
        if (k != null) return k;
        Func<byte, byte, byte, byte, Brush> B = (a, r, g, b) => { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; };
        Func<Brush, double, Pen> P = (br, t) => { var p = new Pen(br, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; };
        k = new Ink
        {
            Dot = light ? B(0xD0, 0x1D, 0x1D, 0x1F) : B(0xE0, 0xFF, 0xFF, 0xFF),
            Hit = B(1, 0, 0, 0),
            LabelBg = light ? B(0xEB, 0xF7, 0xF7, 0xF9) : B(0xE6, 0x2A, 0x2A, 0x2D),
            LabelFg = light ? B(0xFF, 0x1D, 0x1D, 0x1F) : B(0xFF, 0xF5, 0xF5, 0xF7),
            Placeholder = B(0xFF, 0x8E, 0x8E, 0x93),
            Folder = light ? B(0x66, 0xFF, 0xFF, 0xFF) : B(0x33, 0xFF, 0xFF, 0xFF),
            Accent = B(0xFF, 0x0A, 0x84, 0xFF),
        };
        k.Sep = P(light ? B(0x40, 0, 0, 0) : B(0x48, 0xFF, 0xFF, 0xFF), 1);
        k.LabelPen = P(light ? B(0x18, 0, 0, 0) : B(0x30, 0xFF, 0xFF, 0xFF), 1);
        k.FolderPen = P(B(0x70, 0xFF, 0xFF, 0xFF), 1);
        k.Ring = P(k.Accent, 2.5);
        if (light) inkLight = k; else inkDark = k;
        return k;
    }

    FormattedText Text(string s, double em, Brush b, bool bold = false)
    {
        return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceBold : Face, Math.Max(1, em), b, Dpi);
    }

    double gv0, gv1;

    // Lays everything out for the current frame without drawing (hosts need GlassRect before painting).
    public void Measure()
    {
        double u0, u1;
        var cs = Layout(true, true, out u0, out u1);
        U0 = u0; U1 = u1;
        for (int i = 0; i < Items.Count; i++) Items[i].C = cs[i];
        double hide = Hide.X;
        double off = S.HideStyle != HideStyle.Fade ? hide * (Thick + EdgeOff + 10) : 0;
        GlassAlpha = S.HideStyle != HideStyle.Slide ? Clamp01(1 - hide) : 1;
        gv0 = EdgeOff - off; gv1 = gv0 + Thick;
        GlassRect = MapRect(u0, gv0, u1, gv1);
        ShownGlassRect = MapRect(u0, EdgeOff, u1, EdgeOff + Thick);
    }

    public void Draw(DrawingContext dc)
    {
        var ink = GetInk(Light);
        Measure();
        double u0 = U0, u1 = U1, hide = Hide.X;
        bool slide = S.HideStyle != HideStyle.Fade;

        if (Interactive)
        {
            // near-invisible pixels keep the layered window hit-testable where magnified icons stick out
            if ((Hovering || Busy) && hide < 0.5) dc.DrawRectangle(ink.Hit, null, MapRect(u0 - 10, 0, u1 + 10, EdgeOff + PadY + Size * Peak + S.Lift * Unit + 16));
            if (RevealStrip && hide > 0.98) dc.DrawRectangle(ink.Hit, null, MapRect(u0, 0, u1, 3)); // reveal strip at the screen edge
        }
        if (hide > 0.999 && (slide || GlassAlpha < 0.002)) return;

        dc.PushOpacity(GlassAlpha);
        GlassLook.Draw(dc, GlassRect, Radius, S, Light, Blur);
        foreach (var it in Items) DrawItem(dc, it, gv0, gv1, ink);
        if (DrawDragged && Dragging && DragItem != null)
        {
            Point p = MapPoint(DragUV.X, DragUV.Y);
            var r = new Rect(p.X - Size / 2, p.Y - Size / 2, Size, Size);
            dc.PushOpacity(RemoveMode && DragItem.Pinned ? 0.45 : 0.92);
            DrawTile(dc, DragItem, r, Light, Dpi);
            dc.Pop();
            if (RemoveMode && DragItem.Pinned) DrawBubble(dc, Loc.T("Remove"), new Point(p.X, r.Top - 6), ink, 1);
        }
        if (!PickerOpen && LabelA > 0.01 && HoverItem != null && Items.Contains(HoverItem) && HoverItem.IsTile)
        {
            double v = gv0 + PadY + HoverItem.Sz + HoverItem.Lift.X + 10;
            DrawLabel(dc, LabelFor(HoverItem), HoverItem.C, v, ink);
        }
        dc.Pop();
    }

    void DrawItem(DrawingContext dc, DockItem it, double gv0, double gv1, Ink ink)
    {
        double p = Clamp01(it.Presence.X);
        if (p < 0.01) return;
        if (it.Kind == ItemKind.Divider || it.Kind == ItemKind.AutoSep)
        {
            if (it.Kind == ItemKind.Divider && !it.Spec.Line) return;
            dc.PushOpacity(p);
            dc.DrawLine(ink.Sep, MapPoint(it.C, gv0 + PadY * 0.75), MapPoint(it.C, gv1 - PadY * 0.75));
            dc.Pop();
            return;
        }
        double s = Size * Math.Max(0, it.Scale.X) * p;
        it.Sz = s;
        double bounce = it.Bounce >= 0 ? Size * 0.5 * Math.Abs(Math.Sin(Math.PI * it.Bounce / 0.6)) * (1 - it.Bounce / 2.4) : 0;
        double iv = gv0 + PadY + bounce + it.Lift.X;
        Rect r = MapRect(it.C - s / 2, iv, it.C + s / 2, iv + s);
        dc.PushOpacity(p);
        DrawTile(dc, it, r, Light, Dpi);
        if (it == FolderTarget) dc.DrawRoundedRectangle(null, ink.Ring, GlassLook.Inflate(r, 3), s * 0.27, s * 0.27);
        if (S.Indicators && it.Running)
        {
            int n = S.WindowDots ? Math.Min(3, it.Windows.Count) : 1;
            double rad = Math.Max(1.5, Size * 0.038), gap = rad * 2.9;
            for (int k = 0; k < n; k++)
                dc.DrawEllipse(ink.Dot, null, MapPoint(it.C + (k - (n - 1) / 2.0) * gap, gv0 + Math.Max(rad + 1, PadY * 0.45)), rad, rad);
        }
        dc.Pop();
    }

    void DrawLabel(DrawingContext dc, string text, double u, double v, Ink ink)
    {
        var ft = Text(text, 12.5, ink.LabelFg);
        ft.MaxTextWidth = 300; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
        double w = ft.Width + 22, h = ft.Height + 9;
        Point p = MapPoint(u, v);
        Rect b = Edge == Edge.Bottom ? new Rect(p.X - w / 2, p.Y - h, w, h)
               : Edge == Edge.Top ? new Rect(p.X - w / 2, p.Y, w, h)
               : Edge == Edge.Left ? new Rect(p.X, p.Y - h / 2, w, h)
               : new Rect(p.X - w, p.Y - h / 2, w, h);
        b.X = Math.Max(2, Math.Min(W - w - 2, b.X));
        b.Y = Math.Max(2, Math.Min(H - h - 2, b.Y));
        dc.PushOpacity(LabelA);
        dc.DrawRoundedRectangle(ink.LabelBg, ink.LabelPen, b, h / 2, h / 2);
        dc.DrawText(ft, new Point(b.X + 11, b.Y + 4.5));
        dc.Pop();
    }

    void DrawBubble(DrawingContext dc, string text, Point bottomCenter, Ink ink, double alpha)
    {
        var ft = Text(text, 12, ink.LabelFg);
        double w = ft.Width + 18, h = ft.Height + 6;
        var b = new Rect(bottomCenter.X - w / 2, bottomCenter.Y - h, w, h);
        dc.DrawRoundedRectangle(ink.LabelBg, ink.LabelPen, b, h / 2, h / 2);
        dc.DrawText(ft, new Point(b.X + 9, b.Y + 3));
    }

    // ---------- tiles ----------
    static Brush Solid(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
    static readonly Brush TileDark = new LinearGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x3C), Color.FromRgb(0x1C, 0x1C, 0x1E), 90);
    static readonly Brush MusicBg = new LinearGradientBrush(Color.FromRgb(0xFF, 0x5E, 0x7E), Color.FromRgb(0xFA, 0x24, 0x3C), 90);
    static readonly Brush ClockFace = Solid(0xFF, 0xFA, 0xFA, 0xFA), Ink1 = Solid(0xFF, 0x1D, 0x1D, 0x1F), Orange = Solid(0xFF, 0xFF, 0x9F, 0x0A);
    static readonly Brush Green = Solid(0xFF, 0x30, 0xD1, 0x58), Red = Solid(0xFF, 0xFF, 0x45, 0x3A), White = Solid(0xFF, 0xFF, 0xFF, 0xFF), Track = Solid(0x38, 0xFF, 0xFF, 0xFF);

    static Point Polar(Point c, double ang, double len) { return new Point(c.X + Math.Sin(ang) * len, c.Y - Math.Cos(ang) * len); }
    static Pen Round(Brush b, double t) { return new Pen(b, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; }

    public static void DrawTile(DrawingContext dc, DockItem it, Rect r, bool light, double dpi)
    {
        double s = r.Width, rad = s * 0.225;
        if (s < 1) return;
        var c = new Point(r.X + s / 2, r.Y + s / 2);
        Func<string, double, Brush, FormattedText> T = (t, em, b) =>
            new FormattedText(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, FaceBold, Math.Max(1, em), b, dpi);
        switch (it.Kind)
        {
            case ItemKind.Launcher:
                dc.DrawRoundedRectangle(TileDark, null, r, rad, rad);
                double step = s * 0.19, unit = s * 0.115;
                for (int row = 0; row < 3; row++)
                    for (int col = 0; col < 3; col++)
                    {
                        var launchCell = new Rect(c.X + (col - 1) * step - unit / 2, c.Y + (row - 1) * step - unit / 2, unit, unit);
                        dc.DrawRoundedRectangle(White, null, launchCell, unit * 0.27, unit * 0.27);
                    }
                return;
            case ItemKind.App:
                if (it.Icon != null) { dc.DrawImage(it.Icon, r); return; }
                dc.DrawRoundedRectangle(GetInk(light).Placeholder, null, r, rad, rad);
                var letter = T(string.IsNullOrEmpty(it.Name) ? "?" : it.Name.Substring(0, 1).ToUpper(), s * 0.45, White);
                dc.DrawText(letter, new Point(c.X - letter.Width / 2, c.Y - letter.Height / 2));
                return;

            case ItemKind.Folder:
                var ink = GetInk(light);
                dc.DrawRoundedRectangle(ink.Folder, ink.FolderPen, r, rad, rad);
                int n = it.Children.Count, cols = n <= 4 ? 2 : 3;
                double cell = s * 0.8 / cols, x0 = r.X + s * 0.1, y0 = r.Y + s * 0.1;
                for (int i = 0; i < n; i++)
                {
                    var cr = new Rect(x0 + (i % cols) * cell + cell * 0.08, y0 + (i / cols) * cell + cell * 0.08, cell * 0.84, cell * 0.84);
                    if (it.Children[i] != null) dc.DrawImage(it.Children[i], cr);
                    else dc.DrawRoundedRectangle(ink.Placeholder, null, cr, cr.Width * 0.22, cr.Width * 0.22);
                }
                return;

            case ItemKind.Clock:
                dc.DrawRoundedRectangle(TileDark, null, r, rad, rad);
                double R = s * 0.4;
                dc.DrawEllipse(ClockFace, null, c, R, R);
                var tick = new Pen(Ink1, Math.Max(0.6, s * 0.02));
                for (int i = 0; i < 12; i++) dc.DrawLine(tick, Polar(c, i * Math.PI / 6, R * (i % 3 == 0 ? 0.74 : 0.82)), Polar(c, i * Math.PI / 6, R * 0.92));
                var now = DateTime.Now;
                dc.DrawLine(Round(Ink1, s * 0.055), c, Polar(c, (now.Hour % 12 + now.Minute / 60.0) * Math.PI / 6, R * 0.5));
                dc.DrawLine(Round(Ink1, s * 0.035), c, Polar(c, now.Minute * Math.PI / 30, R * 0.8));
                dc.DrawEllipse(Orange, null, c, s * 0.04, s * 0.04);
                return;

            case ItemKind.Battery:
                dc.DrawRoundedRectangle(TileDark, null, r, rad, rad);
                double br = s * 0.32;
                dc.DrawEllipse(null, new Pen(Track, s * 0.085), c, br, br);
                string label = "AC";
                if (Widgets.HasBattery)
                {
                    int pct = Math.Max(0, Math.Min(100, Widgets.Battery));
                    var pen = Round(pct <= 20 && !Widgets.Charging ? Red : Green, s * 0.085);
                    if (pct >= 100) dc.DrawEllipse(null, pen, c, br, br);
                    else if (pct > 0)
                    {
                        double sweep = pct * 3.6 * Math.PI / 180;
                        var g = new StreamGeometry();
                        using (var ctx = g.Open())
                        {
                            ctx.BeginFigure(Polar(c, 0, br), false, false);
                            ctx.ArcTo(Polar(c, sweep, br), new Size(br, br), 0, sweep > Math.PI, SweepDirection.Clockwise, true, false);
                        }
                        dc.DrawGeometry(null, pen, g);
                    }
                    label = pct + (Widgets.Charging ? "+" : "");
                }
                var bt = T(label, s * 0.22, White);
                dc.DrawText(bt, new Point(c.X - bt.Width / 2, c.Y - bt.Height / 2));
                return;

            case ItemKind.SystemTray:
                dc.DrawRoundedRectangle(TileDark, null, r, rad, rad);
                // Notification icon overflow: a chevron above a row of tray dots.
                var trayPen = Round(White, s * 0.055);
                dc.DrawLine(trayPen, new Point(c.X - s * 0.22, c.Y - s * 0.025), new Point(c.X, c.Y - s * 0.23));
                dc.DrawLine(trayPen, new Point(c.X, c.Y - s * 0.23), new Point(c.X + s * 0.22, c.Y - s * 0.025));
                for (int trayDot = -1; trayDot <= 1; trayDot++)
                    dc.DrawEllipse(White, null, new Point(c.X + trayDot * s * 0.16, c.Y + s * 0.18), s * 0.035, s * 0.035);
                return;

            case ItemKind.Notifications:
                dc.DrawRoundedRectangle(TileDark, null, r, rad, rad);
                // Bell outline in the same glass tile style as the other built-in buttons.
                var bellPen = Round(White, s * 0.045);
                var bell = new StreamGeometry();
                using (var bc = bell.Open())
                {
                    bc.BeginFigure(new Point(c.X - s * 0.25, c.Y + s * 0.14), false, true);
                    bc.BezierTo(new Point(c.X - s * 0.15, c.Y + s * 0.045), new Point(c.X - s * 0.17, c.Y - s * 0.01), new Point(c.X - s * 0.17, c.Y - s * 0.08), true, true);
                    bc.BezierTo(new Point(c.X - s * 0.17, c.Y - s * 0.32), new Point(c.X + s * 0.17, c.Y - s * 0.32), new Point(c.X + s * 0.17, c.Y - s * 0.08), true, true);
                    bc.BezierTo(new Point(c.X + s * 0.17, c.Y - s * 0.01), new Point(c.X + s * 0.15, c.Y + s * 0.045), new Point(c.X + s * 0.25, c.Y + s * 0.14), true, true);
                }
                dc.DrawGeometry(null, bellPen, bell);
                dc.DrawEllipse(White, null, new Point(c.X, c.Y + s * 0.235), s * 0.045, s * 0.035);
                return;

            case ItemKind.ControlCenter:
                // two switches, one off and one on, like the macOS Control Center symbol
                dc.DrawRoundedRectangle(TileDark, null, r, rad, rad);
                double pw = s * 0.54, ph = s * 0.2, px = c.X - pw / 2, kr = ph * 0.32;
                var upper = new Rect(px, c.Y - ph - s * 0.045, pw, ph);
                var lower = new Rect(px, c.Y + s * 0.045, pw, ph);
                dc.DrawRoundedRectangle(null, new Pen(White, Math.Max(0.8, s * 0.03)), upper, ph / 2, ph / 2);
                dc.DrawEllipse(White, null, new Point(upper.Left + ph / 2, upper.Top + ph / 2), kr, kr);
                dc.DrawRoundedRectangle(White, null, lower, ph / 2, ph / 2);
                dc.DrawEllipse(Ink1, null, new Point(lower.Right - ph / 2, lower.Top + ph / 2), kr, kr);
                return;

            case ItemKind.Media:
                if (Widgets.Art != null)
                {
                    dc.PushClip(new RectangleGeometry(r, rad, rad));
                    dc.DrawImage(Widgets.Art, r);
                    dc.Pop();
                }
                else
                {
                    dc.DrawRoundedRectangle(MusicBg, null, r, rad, rad);
                    var note = T("♫", s * 0.5, White);
                    dc.DrawText(note, new Point(c.X - note.Width / 2, c.Y - note.Height / 2));
                }
                if (Widgets.HasMedia)
                {
                    double bR = s * 0.15;
                    var bc = new Point(r.Right - bR - s * 0.06, r.Bottom - bR - s * 0.06);
                    dc.DrawEllipse(Solid(0xE6, 0xFF, 0xFF, 0xFF), null, bc, bR, bR);
                    if (Widgets.Playing)
                    {
                        double bw = bR * 0.28, bh = bR * 0.9;
                        dc.DrawRectangle(Ink1, null, new Rect(bc.X - bw * 1.6, bc.Y - bh / 2, bw, bh));
                        dc.DrawRectangle(Ink1, null, new Rect(bc.X + bw * 0.6, bc.Y - bh / 2, bw, bh));
                    }
                    else
                    {
                        var tri = new StreamGeometry();
                        using (var ctx = tri.Open())
                        {
                            ctx.BeginFigure(new Point(bc.X - bR * 0.3, bc.Y - bR * 0.45), true, true);
                            ctx.LineTo(new Point(bc.X + bR * 0.5, bc.Y), true, false);
                            ctx.LineTo(new Point(bc.X - bR * 0.3, bc.Y + bR * 0.45), true, false);
                        }
                        dc.DrawGeometry(Ink1, null, tri);
                    }
                }
                return;
        }
    }

    // A small picture of any item, for lists in Settings.
    public static ImageSource TileImage(ItemSpec spec, bool light)
    {
        if (spec.Kind == ItemKind.App) return Shell.Icon(spec.Path);
        var it = DockItem.ForSpec(spec);
        var g = new DrawingGroup();
        using (var dc = g.Open())
        {
            if (spec.Kind == ItemKind.Divider) dc.DrawRectangle(GetInk(light).Accent, null, new Rect(30, 4, 4, 56));
            else DrawTile(dc, it, new Rect(0, 0, 64, 64), light, 1);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 64, 64));
        }
        var img = new DrawingImage(g);
        img.Freeze();
        return img;
    }

    // ---------- pointer editing ----------
    public DockItem HitItem(double u, bool dividers = false)
    {
        foreach (var it in Items)
        {
            if (it.Removing || it.Presence.X < 0.5 || it.Kind == ItemKind.AutoSep || (it.Kind == ItemKind.Divider && !dividers)) continue;
            if (Math.Abs(u - it.C) <= Slot(it, true) * Clamp01(it.Presence.X) / 2) return it;
        }
        return null;
    }

    bool InBand(double v) { return v >= EdgeOff - 2 && v <= EdgeOff + Thick + 2; }
    int EndAt(double u, double v)
    {
        if (!InBand(v)) return 0;
        if (u >= U0 - 10 && u <= U0 + Math.Max(4, PadX * 0.6)) return -1;
        if (u <= U1 + 10 && u >= U1 - Math.Max(4, PadX * 0.6)) return 1;
        return 0;
    }

    public void PointerDown(double u, double v)
    {
        pressed = true; pressU = u; pressV = v; mode = Mode.None;
        pressEnd = Hovering ? EndAt(u, v) : 0;
        pressItem = Hovering && pressEnd == 0 ? HitItem(u, true) : null;
    }

    public void PointerMove(double u, double v)
    {
        MouseU = u; MouseV = v;
        if (pressed && mode == Mode.None && (Math.Abs(u - pressU) > 5 || Math.Abs(v - pressV) > 5))
        {
            if (pressItem != null && pressItem.Kind == ItemKind.Divider && Math.Abs(v - pressV) > Math.Abs(u - pressU)) { mode = Mode.ResizeIcons; resizeStart = S.IconSize; }
            else if (pressEnd != 0) { mode = Mode.ResizeWidth; resizeStart = (U1 - U0) / Unit; }
            else if (pressItem != null) BeginDrag();
        }
        switch (mode)
        {
            case Mode.ResizeIcons:
                S.Set("IconSize", Math.Round(resizeStart + (v - pressV) / Math.Max(0.25, S.Scale / 100)));
                Changed();
                return;
            case Mode.ResizeWidth:
                S.Set("MinLength", Math.Round(resizeStart + (u - pressU) * pressEnd * (Align == Align.Center ? 2 : 1) / Unit));
                Changed();
                return;
            case Mode.Move:
                UpdateDrag(u, v);
                return;
        }
        if (Hide.X > 0.5) return;
        if (u >= U0 && u <= U1 && InBand(v)) Hovering = true;
        else if (v > EdgeOff + PadY + Size * Peak + S.Lift * Unit + 16 || v < -4 || u < U0 - 10 || u > U1 + 10) Hovering = false;
        HoverItem = Hovering ? HitItem(u) : null;
        Kick();
    }

    // Returns the item that was clicked (not dragged), if any.
    public DockItem PointerUp(double u, double v)
    {
        var m = mode;
        var p = pressItem;
        pressed = false; pressItem = null;
        if (m == Mode.Move) { EndDrag(u, v, false); return null; }
        mode = Mode.None;
        if (m != Mode.None) return null;
        return p != null && p.IsTile && HitItem(u) == p ? p : null;
    }

    public void PointerLeave()
    {
        if (Busy) return;
        Hovering = false; HoverItem = null;
        Kick();
    }

    public void Cancel()
    {
        if (mode == Mode.Move) EndDrag(MouseU, MouseV, true);
        pressed = false; pressItem = null; mode = Mode.None;
    }

    // "ns" / "we" when the pointer is over something that resizes the dock.
    public string CursorHint(double u, double v)
    {
        string across = Vertical ? "we" : "ns", along = Vertical ? "ns" : "we";
        if (mode == Mode.ResizeIcons) return across;
        if (mode == Mode.ResizeWidth) return along;
        if (!Hovering || mode != Mode.None) return null;
        if (EndAt(u, v) != 0) return along;
        var it = HitItem(u, true);
        return it != null && it.Kind == ItemKind.Divider ? across : null;
    }

    void BeginDrag()
    {
        mode = Mode.Move;
        DragItem = pressItem;
        Hovering = false; HoverItem = null;
        DragItem.Presence.T = 0;
        DragUV = new Point(MouseU, MouseV);
        DragBegan(DragItem);
        Kick();
    }

    void UpdateDrag(double u, double v)
    {
        DragUV = new Point(u, v);
        bool outside = v > EdgeOff + Thick + Size * 1.1 || v < -Size || u < U0 - Size || u > U1 + Size;
        RemoveMode = outside;
        TargetAt(u, outside);
        DragMoved(DragItem, u, v, outside && DragItem.Pinned);
        Kick();
    }

    void TargetAt(double u, bool none)
    {
        foreach (var it in Items) it.Gap.T = 0;
        FolderTarget = null;
        if (none) return;
        var over = HitItem(u);
        if (over != null && over.Kind == ItemKind.Folder && (DragItem == null || DragItem.Kind == ItemKind.App) && Math.Abs(u - over.C) < Size * 0.32) FolderTarget = over;
        else Items[InsertIndex(u)].Gap.T = 1;
    }

    // Index in Items before which a drop at u lands; always inside the pinned section.
    public int InsertIndex(double u)
    {
        double a, b;
        var cs = Layout(false, false, out a, out b);
        int s = Items.IndexOf(autoSep);
        for (int i = 0; i < s; i++)
            if (Items[i] != DragItem && !Items[i].Removing && u < cs[i]) return i;
        return s;
    }

    int SpecIndex(int display)
    {
        int n = 0;
        for (int i = 0; i < display && i < Items.Count; i++) if (Items[i].Spec != null && !Items[i].Removing) n++;
        return n;
    }

    void EndDrag(double u, double v, bool cancel)
    {
        var it = DragItem;
        int idx = SpecIndex(InsertIndex(u));
        var folder = FolderTarget;
        bool remove = RemoveMode, poof = false;
        mode = Mode.None; DragItem = null; FolderTarget = null; RemoveMode = false;
        foreach (var x in Items) x.Gap.T = 0;
        if (cancel || (remove && !it.Pinned) || it == folder) it.Presence.T = 1;
        else if (remove) { S.Items.Remove(it.Spec); poof = true; Changed(); }
        else if (folder != null)
        {
            var spec = it.Spec ?? new ItemSpec { Kind = ItemKind.App, Path = it.Path };
            if (it.Spec != null) S.Items.Remove(it.Spec); else it.Removing = true;
            if (folder.Spec.Children == null) folder.Spec.Children = new List<ItemSpec>();
            folder.Spec.Children.Add(spec);
            Changed();
        }
        else if (it.Spec != null)
        {
            int old = S.Items.IndexOf(it.Spec);
            S.Items.RemoveAt(old);
            if (idx > old) idx--;
            S.Items.Insert(Math.Min(idx, S.Items.Count), it.Spec);
            it.Presence.T = 1;
            Changed();
        }
        else
        {
            S.Items.Insert(Math.Min(idx, S.Items.Count), new ItemSpec { Kind = ItemKind.App, Path = it.Path }); // dragging a running app in pins it
            it.Removing = true;
            Changed();
        }
        DragEnded(poof);
        Kick();
    }

    // ---------- drops from Explorer ----------
    public void ExternalOver(double u) { TargetAt(u, false); Kick(); }
    public void ExternalLeave() { foreach (var it in Items) it.Gap.T = 0; FolderTarget = null; Kick(); }

    public void ExternalDrop(IEnumerable<string> paths, double u)
    {
        TargetAt(u, false);
        var folder = FolderTarget;
        int idx = SpecIndex(InsertIndex(u));
        foreach (var p in paths)
        {
            var spec = new ItemSpec { Kind = ItemKind.App, Path = p };
            if (folder != null)
            {
                if (folder.Spec.Children == null) folder.Spec.Children = new List<ItemSpec>();
                folder.Spec.Children.Add(spec);
            }
            else if (!S.Items.Any(i => i.Kind == ItemKind.App && string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase)))
                S.Items.Insert(Math.Min(idx++, S.Items.Count), spec);
        }
        ExternalLeave();
        Changed();
    }
}
