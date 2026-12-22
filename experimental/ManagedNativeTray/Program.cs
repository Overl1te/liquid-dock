using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using ManagedShell.WindowsTray;

namespace LiquidDock.Experiments
{
    internal static class Program
    {
        internal const string Title = "Liquid Dock • экспериментальный трей";
        internal const string OptIn = "--experimental-native-tray";

        [STAThread]
        static int Main(string[] args)
        {
            // Compiling or accidentally double-clicking this EXE never registers a shell tray.
            if (args.Length != 1 || args[0] != OptIn) return 2;

            bool first;
            using (var mutex = new Mutex(true, @"Local\LiquidDock.Experimental.ManagedNativeTray", out first))
            {
                if (!first) return 3;
                if (!ExplorerIsOnlyTray() || OtherDockRunning())
                {
                    MessageBox.Show("Для теста сначала штатно закройте Liquid Dock, RetroBar и другие заменители панели задач. Обычная панель Проводника должна оставаться запущенной. Ничего принудительно не останавливается.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return 3;
                }

                // The explicit command-line flag AND a default-No confirmation are required.
                var decision = MessageBox.Show(
                    "Это отдельный эксперимент с настоящими значками. На время теста ManagedShell создаст свой скрытый системный трей и попросит приложения повторно зарегистрировать значки. Проводник не закрывается, оболочка Winlogon и автозапуск не меняются. Для сбора старых значков библиотека может временно переключить скрытие значков Explorer. При штатном выходе регистрация повторится обратно. Некоторые приложения могут потерять значок до ручного повторного запуска. Не тестируйте во время важной работы; лучше в виртуальной машине Windows. Тест автоматически завершится через 5 минут. Продолжить?",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (decision != MessageBoxResult.Yes) return 0;

                return RunTray();
            }
        }

        static int RunTray()
        {
            NotificationArea area = null;
            TrayService tray = null;
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                // Use the tray service only: not ShellManager, its taskbar/tasks or AppBar manager.
                tray = new TrayService();
                area = new NotificationArea(NotificationArea.DEFAULT_PINNED, tray, new ExplorerTrayService());
                area.Initialize();
                if (area.IsFailed || area.Handle == IntPtr.Zero)
                {
                    MessageBox.Show("Не удалось запустить экспериментальный трей. Тест будет закрыт.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return 4;
                }
                var window = new TrayWindow(area);
                app.MainWindow = window;
                app.SessionEnding += (s, e) => window.Close();
                return app.Run(window);
            }
            catch (Exception e)
            {
                MessageBox.Show("Эксперимент остановлен: " + e.GetType().Name + ". Закройте тест и проверьте обычный трей.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return 5;
            }
            finally
            {
                // ManagedShell destroys its temporary Shell_TrayWnd and notifies apps to
                // re-register against Explorer on Dispose. If Initialize failed after
                // creating the temporary window, NotificationArea.Dispose may no-op;
                // directly dispose TrayService when we verify an owned tray exists.
                try
                {
                    if (area != null && !area.IsFailed && area.Handle != IntPtr.Zero)
                        area.Dispose();
                    else if (tray != null && OwnTrayExists())
                        tray.Dispose();
                }
                catch
                {
                    MessageBox.Show("Не удалось завершить трей штатно. После закрытия проверьте значки в Проводнике: при необходимости перезапустите только приложение, значок которого исчез.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        static bool OtherDockRunning()
        {
            foreach (var name in new[] { "LiquidDock", "RetroBar", "CairoDesktop" })
            {
                var processes = Process.GetProcessesByName(name);
                try { if (processes.Length > 0) return true; }
                finally { foreach (var p in processes) p.Dispose(); }
            }
            return false;
        }

        delegate bool EnumProc(IntPtr hwnd, IntPtr param);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder b, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        static void ForTrayWindows(Action<uint> action)
        {
            EnumWindows((h, l) =>
            {
                var name = new StringBuilder(128);
                if (GetClassName(h, name, name.Capacity) > 0 && name.ToString() == "Shell_TrayWnd")
                {
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (pid != 0) action(pid);
                }
                return true;
            }, IntPtr.Zero);
        }

        static bool ExplorerIsOnlyTray()
        {
            int count = 0; bool explorer = true;
            ForTrayWindows(pid =>
            {
                count++;
                try { using (var p = Process.GetProcessById((int)pid)) explorer &= String.Equals(p.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase); }
                catch { explorer = false; }
            });
            return count == 1 && explorer;
        }

        static bool OwnTrayExists()
        {
            uint own;
            using (var process = Process.GetCurrentProcess()) own = (uint)process.Id;
            bool found = false;
            ForTrayWindows(pid => { if (pid == own) found = true; });
            return found;
        }
    }
}
