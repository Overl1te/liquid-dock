using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.Common.Helpers;
using ManagedShell.Interop;
using ManagedShell.WindowsTray;

namespace LiquidDock.Experiments
{
    // Standalone presentation component. All displayed icons and click targets are the
    // actual ManagedShell NotifyIcon objects, not process names or executable shortcuts.
    internal sealed class TrayWindow : Window
    {
        static readonly Brush TextPrimary = ColorBrush(0xFF, 0xF6, 0xF7, 0xFA);
        static readonly Brush TextSecondary = ColorBrush(0xFF, 0xA8, 0xAD, 0xBA);
        static readonly Brush Hover = ColorBrush(0x30, 0xFF, 0xFF, 0xFF);
        static readonly Brush Ring = ColorBrush(0x50, 0xFF, 0xFF, 0xFF);
        readonly NotificationArea area;
        readonly ItemsControl icons;
        readonly TextBlock status;
        readonly TextBlock empty;
        readonly DispatcherTimer deadline;
        readonly DateTime ends = DateTime.UtcNow.AddMinutes(5);

        public TrayWindow(NotificationArea notificationArea)
        {
            area = notificationArea;
            Title = Program.Title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = true; // A normal, explicitly closable window, never a permanent dock replacement.
            Width = 340;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 490;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            WindowStartupLocation = WindowStartupLocation.Manual;

            var frame = new Border
            {
                CornerRadius = new CornerRadius(24),
                BorderBrush = Ring,
                BorderThickness = new Thickness(1),
                Background = new LinearGradientBrush(Color.FromArgb(0xF7, 0x2E, 0x31, 0x3A), Color.FromArgb(0xF7, 0x1C, 0x1D, 0x24), 90),
                Padding = new Thickness(18),
                Margin = new Thickness(9)
            };
            frame.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = .45 };
            var layout = new StackPanel();
            frame.Child = layout;
            Content = frame;

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent };
            var close = new Button
            {
                Content = "×", FontSize = 21, FontWeight = FontWeights.Normal, Width = 32, Height = 32,
                Foreground = TextPrimary, Background = Hover, BorderThickness = new Thickness(0), ToolTip = "Завершить тест и восстановить системный трей"
            };
            close.Click += (s, e) => Close();
            AutomationProperties.SetName(close, "Завершить тест");
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            var heading = new StackPanel();
            heading.Children.Add(new TextBlock { Text = "Системный трей", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = TextPrimary });
            heading.Children.Add(new TextBlock { Text = "ЭКСПЕРИМЕНТ • ТОЛЬКО ВРУЧНУЮ", FontSize = 10, Foreground = TextSecondary, Margin = new Thickness(0, 3, 0, 0) });
            header.Children.Add(heading);
            heading.MouseLeftButtonDown += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
            layout.Children.Add(header);

            icons = new ItemsControl { ItemsSource = area.AllIcons, ItemTemplate = IconTemplate(), HorizontalAlignment = HorizontalAlignment.Center };
            var wrap = new FrameworkElementFactory(typeof(WrapPanel));
            wrap.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
            wrap.SetValue(WrapPanel.ItemWidthProperty, 45.0);
            wrap.SetValue(WrapPanel.ItemHeightProperty, 45.0);
            icons.ItemsPanel = new ItemsPanelTemplate(wrap);
            var iconHost = new Border
            {
                CornerRadius = new CornerRadius(16), Background = ColorBrush(0x66, 0x11, 0x14, 0x1C),
                BorderBrush = ColorBrush(0x22, 0xE0, 0xE0, 0xEA), BorderThickness = new Thickness(1), Padding = new Thickness(6)
            };
            var iconStack = new StackPanel();
            var scroll = new ScrollViewer { MaxHeight = 225, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = icons };
            iconStack.Children.Add(scroll);
            empty = new TextBlock
            {
                Text = "Ожидаем повторной регистрации значков приложений. Если список не заполнится, завершите тест.",
                Foreground = TextSecondary, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(12)
            };
            iconStack.Children.Add(empty);
            iconHost.Child = iconStack;
            layout.Children.Add(iconHost);
            status = new TextBlock { Foreground = TextSecondary, FontSize = 11, Margin = new Thickness(2, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
            layout.Children.Add(status);
            layout.Children.Add(new TextBlock { Text = "ЛКМ / ПКМ — действия самого приложения. Esc — безопасный выход.", Foreground = TextSecondary, FontSize = 11, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap });

            if (area.AllIcons is INotifyCollectionChanged changed) changed.CollectionChanged += Changed;
            deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            deadline.Tick += (s, e) => { if (DateTime.UtcNow >= ends) Close(); else RefreshStatus(); };
            Loaded += (s, e) =>
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Left + (wa.Width - ActualWidth) / 2;
                Top = Math.Max(wa.Top, wa.Bottom - ActualHeight - 80);
                UpdatePlacement();
                RefreshStatus();
                deadline.Start();
            };
            LocationChanged += (s, e) => UpdatePlacement();
            SizeChanged += (s, e) => UpdatePlacement();
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
            Closed += (s, e) =>
            {
                deadline.Stop();
                if (area.AllIcons is INotifyCollectionChanged view) view.CollectionChanged -= Changed;
                icons.ItemsSource = null;
            };
        }

        static Brush ColorBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush;
        }

        DataTemplate IconTemplate()
        {
            var cell = new FrameworkElementFactory(typeof(Border));
            cell.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            cell.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            cell.SetValue(Border.MarginProperty, new Thickness(2));
            cell.SetValue(Border.CursorProperty, Cursors.Hand);
            cell.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Title"));
            cell.SetBinding(AutomationProperties.NameProperty, new Binding("Title"));
            var image = new FrameworkElementFactory(typeof(Image));
            image.SetBinding(Image.SourceProperty, new Binding("Icon"));
            image.SetBinding(AutomationProperties.NameProperty, new Binding("Title"));
            image.SetValue(AutomationProperties.AutomationIdProperty, "NativeTrayIconImage");
            image.SetValue(Image.WidthProperty, 25.0);
            image.SetValue(Image.HeightProperty, 25.0);
            image.SetValue(Image.StretchProperty, Stretch.Uniform);
            image.SetValue(Image.IsHitTestVisibleProperty, false);
            cell.AppendChild(image);

            cell.AddHandler(Mouse.MouseEnterEvent, new MouseEventHandler(Enter));
            cell.AddHandler(Mouse.MouseLeaveEvent, new MouseEventHandler(Leave));
            cell.AddHandler(Mouse.MouseMoveEvent, new MouseEventHandler(Move));
            cell.AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler(Down));
            cell.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler(Up));
            return new DataTemplate(typeof(NotifyIcon)) { VisualTree = cell };
        }

        void Changed(object sender, NotifyCollectionChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(RefreshStatus), DispatcherPriority.Background);
        }

        void RefreshStatus()
        {
            int count = icons.Items.Count;
            empty.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var left = ends - DateTime.UtcNow;
            status.Text = count + " настоящих значков  ·  выход через " + Math.Max(0, (int)left.TotalMinutes) + ":" + Math.Max(0, left.Seconds).ToString("00");
        }

        static NativeMethods.Rect ElementRect(FrameworkElement element)
        {
            // NativeMethods.Rect follows Win32 RECT: use absolute screen pixels.
            Point a = element.PointToScreen(new Point(0, 0));
            Point b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return new NativeMethods.Rect { Left = (int)a.X, Top = (int)a.Y, Right = (int)b.X, Bottom = (int)b.Y };
        }

        void UpdatePlacement()
        {
            if (!IsLoaded || !IsVisible) return;
            area.SetTrayHostSizeData(new TrayHostSizeData { edge = NativeMethods.ABEdge.ABE_BOTTOM, rc = ElementRect(this) });
        }

        void WithIcon(object sender, Action<NotifyIcon, Border> act)
        {
            var cell = sender as Border;
            var icon = cell == null ? null : cell.DataContext as NotifyIcon;
            if (icon == null) return;
            // A disappearing app must not throw through WPF's input dispatcher.
            try { act(icon, cell); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        void Enter(object sender, MouseEventArgs e)
        {
            WithIcon(sender, (icon, cell) =>
            {
                cell.Background = Hover;
                icon.Placement = ElementRect(cell);
                icon.IconMouseEnter(MouseHelper.GetCursorPositionParam());
            });
            e.Handled = true;
        }

        void Leave(object sender, MouseEventArgs e)
        {
            WithIcon(sender, (icon, cell) =>
            {
                cell.Background = Brushes.Transparent;
                icon.IconMouseLeave(MouseHelper.GetCursorPositionParam());
            });
            e.Handled = true;
        }

        void Move(object sender, MouseEventArgs e)
        {
            WithIcon(sender, (icon, cell) => icon.IconMouseMove(MouseHelper.GetCursorPositionParam()));
            e.Handled = true;
        }

        void Down(object sender, MouseButtonEventArgs e)
        {
            // No simulated global click: the actual icon's callback receives the input,
            // following the library's documented mouse-down/up/version handling.
            var button = e.ChangedButton;
            if (button != MouseButton.Left && button != MouseButton.Right && button != MouseButton.Middle) return;
            WithIcon(sender, (icon, cell) =>
            {
                icon.Placement = ElementRect(cell);
                UpdatePlacement();
                icon.IconMouseDown(button, MouseHelper.GetCursorPositionParam(), System.Windows.Forms.SystemInformation.DoubleClickTime);
            });
            e.Handled = true;
        }

        void Up(object sender, MouseButtonEventArgs e)
        {
            var button = e.ChangedButton;
            if (button != MouseButton.Left && button != MouseButton.Right && button != MouseButton.Middle) return;
            WithIcon(sender, (icon, cell) =>
            {
                icon.Placement = ElementRect(cell);
                UpdatePlacement();
                icon.IconMouseUp(button, MouseHelper.GetCursorPositionParam(), System.Windows.Forms.SystemInformation.DoubleClickTime);
            });
            e.Handled = true;
        }
    }
}
