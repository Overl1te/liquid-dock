using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

sealed class WindowPicker : StackPanel
{
    internal sealed class Entry
    {
        public IntPtr Handle;
        public uint ProcessId;
        public string Title;
        public bool Explorer;
        public bool Alive()
        {
            uint pid;
            return N.IsWindowVisible(Handle) && N.GetWindowThreadProcessId(Handle, out pid) != 0 && pid == ProcessId;
        }
    }

    readonly StackPanel rows = new StackPanel { Orientation = Orientation.Horizontal };
    readonly List<CardView> cards = new List<CardView>();
    sealed class CardView
    {
        public Grid Host, PreviewArea;
        public Border Image;
    }
    readonly CancellationTokenSource pending = new CancellationTokenSource();
    static readonly SemaphoreSlim previewSlots = new SemaphoreSlim(2);
    readonly Action close;
    bool disposed;
    ContextMenu active;
    internal bool MenuOpen { get { return active != null; } }
    public WindowPicker(string name, List<Entry> entries, Action close)
        : this(name, entries, close, null, 600) { }

    public WindowPicker(string name, List<Entry> entries, Action close, ImageSource icon, double availableWidth)
    {
        this.close = close;
        double room = Math.Max(112, availableWidth - 26);
        double tile = Math.Min(218, room);
        Width = Math.Min(room, tile * entries.Count);
        var strip = new ScrollViewer { Content = rows, Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            PanningMode = PanningMode.HorizontalOnly };
        strip.PreviewMouseWheel += (s, e) =>
        {
            if (strip.ScrollableWidth <= 0) return;
            strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta * 0.9);
            e.Handled = true;
        };
        Children.Add(strip);
        foreach (var entry in entries)
        {
            var card = Card(entry, icon, tile);
            cards.Add(card);
            rows.Children.Add(card.Host);
        }
        var token = pending.Token;
        for (int offset = 0; offset < Math.Min(2, entries.Count); offset++)
        {
            int start = offset;
            Task.Run(async () =>
            {
                for (int i = start; i < entries.Count && !token.IsCancellationRequested; i += 2)
                {
                    try { await previewSlots.WaitAsync(token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    System.Windows.Media.Imaging.BitmapSource thumb = null;
                    try { if (!token.IsCancellationRequested) thumb = WindowPreview.Capture(entries[i]); }
                    finally { previewSlots.Release(); }
                    if (thumb == null || token.IsCancellationRequested) continue;
                    var target = cards[i].Image;
                    var bitmap = thumb;
                    await Dispatcher.InvokeAsync(new Action(() =>
                    {
                        if (disposed) return;
                        target.Background = new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
                        target.Child = null;
                    })).Task.ConfigureAwait(false);
                }
            });
        }
    }

    CardView Card(Entry entry, ImageSource icon, double width)
    {
        var card = new CardView();
        card.Host = new Grid { Width = width - 6, Margin = new Thickness(3, 2, 3, 2) };
        card.Host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(135) });
        card.Host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
        var brush = new SolidColorBrush(Color.FromArgb(Theme.Light ? (byte)22 : (byte)65, 0, 0, 0));
        card.PreviewArea = new Grid { Margin = new Thickness(5, 5, 5, 0) };
        card.Image = new Border { CornerRadius = new CornerRadius(9), Background = brush,
            Child = new Image { Source = icon, Width = 29, Height = 29, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        card.PreviewArea.Children.Add(card.Image);
        // A single button opens the window. The caption and visible preview are layered above it.
        var open = new Button { Padding = new Thickness(0), ToolTip = entry.Title };
        open.SetResourceReference(Control.BackgroundProperty, "Menu");
        AutomationProperties.SetName(open, entry.Title);
        open.Click += delegate { Pick(entry, Command.Open); };
        Grid.SetRowSpan(open, 2);
        card.Host.Children.Add(open);
        card.PreviewArea.IsHitTestVisible = false;
        card.Host.Children.Add(card.PreviewArea);
        var caption = new DockPanel { Margin = new Thickness(7, 0, 3, 0), IsHitTestVisible = false };
        if (icon != null)
        {
            var small = new Image { Source = icon, Width = 15, Height = 15, Margin = new Thickness(0, 0, 6, 0) };
            DockPanel.SetDock(small, System.Windows.Controls.Dock.Left);
            caption.Children.Add(small);
        }
        caption.Children.Add(new TextBlock { Text = entry.Title, FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetRow(caption, 1);
        card.Host.Children.Add(caption);
        var x = new Button { Content = "\u00d7", FontSize = 16, Width = 23, Height = 23,
            Background = new SolidColorBrush(Color.FromArgb(215, 37, 37, 41)), Foreground = Brushes.White,
            Padding = new Thickness(0), Margin = new Thickness(8), Visibility = Visibility.Hidden,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            ToolTip = Loc.T("Close window") };
        AutomationProperties.SetName(x, Loc.T("Close window"));
        x.Click += delegate { Pick(entry, Command.Close); };
        card.Host.MouseEnter += delegate { x.Visibility = Visibility.Visible; };
        card.Host.MouseLeave += delegate { x.Visibility = Visibility.Hidden; };
        card.Host.Children.Add(x);
        card.Host.PreviewMouseRightButtonUp += (sender, e) =>
        {
            e.Handled = true;
            ShowMenu(entry, open);
        };
        return card;
    }

    public void DisposePicker()
    {
        if (disposed) return;
        disposed = true;
        pending.Cancel();
        if (active != null) active.IsOpen = false;
    }
    internal enum Command { Open, Minimize, Close }

    void ShowMenu(Entry entry, Button target)
    {
        if (disposed || MenuOpen || !entry.Alive()) return;
        var menu = new ContextMenu { PlacementTarget = target };
        active = menu;
        Action<string, Command> add = (label, command) =>
        {
            var item = new MenuItem { Header = Loc.T(label) };
            item.Click += delegate { Pick(entry, command); };
            menu.Items.Add(item);
        };
        add(N.IsIconic(entry.Handle) ? "Restore" : "Open", Command.Open);
        add("Minimize", Command.Minimize);
        menu.Items.Add(new Separator());
        add("Close window", Command.Close);
        var leave = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        leave.Tick += delegate { if (!menu.IsMouseOver && !IsMouseOver) menu.IsOpen = false; };
        menu.MouseLeave += delegate { leave.Start(); };
        menu.MouseEnter += delegate { leave.Stop(); };
        System.Windows.Input.MouseEventHandler StartLeave = delegate { leave.Start(); };
        MouseLeave += StartLeave;
        leave.Start();
        menu.Closed += delegate { MouseLeave -= StartLeave; leave.Stop(); active = null; };
        App.Popup(menu);
    }

    void Pick(Entry entry, Command command)
    {
        if (disposed) return;
        close();
        Execute(entry, command);
    }

    internal static void Execute(Entry entry, Command command)
    {
        if (!entry.Alive()) return;
        switch (command)
        {
            case Command.Open: Apps.Focus(entry.Handle); break;
            case Command.Minimize: N.ShowWindow(entry.Handle, N.SW_MINIMIZE); break;
            case Command.Close: N.PostMessage(entry.Handle, N.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); break;
        }
    }

    public static List<Entry> Snapshot(IEnumerable<IntPtr> handles)
    {
        var result = new List<Entry>();
        foreach (var h in handles.Distinct())
        {
            uint pid;
            if (!N.IsWindowVisible(h) || N.GetWindowThreadProcessId(h, out pid) == 0) continue;
            string title = N.WindowText(h);
            if (!string.IsNullOrWhiteSpace(title))
                result.Add(new Entry { Handle = h, ProcessId = pid, Title = title, Explorer = N.ClassOf(h) == "CabinetWClass" });
        }
        return result;
    }
}
