// Small shell icons and application discovery off the WPF dispatcher.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

internal static class StartAssets
{
    static readonly BlockingCollection<Action> iconJobs = new BlockingCollection<Action>(256);
    // Access image cache only on the worker. Frozen images can cross WPF threads.
    static readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
    static Thread iconWorker;
    static bool loading, pinsStarted, catalogReady;
    internal static bool PinsLoading { get; private set; }
    internal static List<string> WindowsPins = new List<string>();
    static DateTime checkedAt;
    static List<LaunchEntry> apps = new List<LaunchEntry>(), docs = new List<LaunchEntry>();
    internal static event Action Updated = delegate {};
    internal static List<LaunchEntry> Apps { get { return apps; } }
    internal static List<LaunchEntry> Documents { get { return docs; } }
    internal static bool Loading { get { return loading; } }

    static Thread Worker(ThreadStart start, string name)
    {
        var thread = new Thread(start) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    }

    internal static void Prefetch()
    {
        if (loading || (DateTime.UtcNow - checkedAt).TotalSeconds < 60) return;
        loading = true;
        var ui = Application.Current.Dispatcher;
        if (!pinsStarted && !App.S.StartWindowsPinsImported)
        {
            pinsStarted = PinsLoading = true;
            Worker(() =>
            {
                var pins = StartPinsWindows.Read();
                ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    WindowsPins = pins; PinsLoading = false; ImportPins(); Updated();
                }));
            }, "Liquid Dock Windows Start pins");
        }
        Worker(() =>
        {
            List<LaunchEntry> found = null, files = null;
            try { found = LaunchCatalog.Read(); files = StartModel.RecentDocuments(); }
            catch (Exception e) { Store.Log("Start catalog: " + e.Message); }
            ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (found != null) apps = found;
                if (files != null) docs = files;
                checkedAt = DateTime.UtcNow; loading = false; catalogReady = true; ImportPins(); Updated();
            }));
        }, "Liquid Dock Start catalog");
    }

    static void ImportPins()
    {
        if (!catalogReady || PinsLoading || WindowsPins.Count == 0) return;
        var catalog = new HashSet<string>(apps.ConvertAll(a => a.Target), StringComparer.OrdinalIgnoreCase);
        if (StartModel.ImportWindowsPins(App.S, WindowsPins.FindAll(catalog.Contains)))
        {
            App.Changed();
            App.Save();
        }
    }

    internal static void Bind(Image image, string target)
    {
        var ui = image.Dispatcher;
        var weak = new WeakReference(image);
        if (iconWorker == null)
            iconWorker = Worker(() => { foreach (var job in iconJobs.GetConsumingEnumerable()) job(); }, "Liquid Dock Start icons");
        iconJobs.TryAdd(() =>
        {
            var existing = weak.Target as Image;
            if (existing == null) return;
            ImageSource source;
            if (!icons.TryGetValue(target, out source))
            {
                try { source = Shell.LoadIcon(target, 48); }
                catch { source = null; }
                if (icons.Count >= 1200) icons.Clear();
                icons[target] = source;
            }
            if (source == null || ui.HasShutdownStarted) return;
            ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                var img = weak.Target as Image;
                if (img != null)
                {
                    img.Source = source;
                    var parent = img.Parent as Grid;
                    if (parent != null)
                        foreach (UIElement child in parent.Children)
                            if (child != img) child.Visibility = Visibility.Collapsed;
                }
            }));
        });
    }
}
