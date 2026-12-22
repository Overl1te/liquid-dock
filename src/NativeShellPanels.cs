// Native Explorer panels: don't recreate notification icons or scrape app names.
// Invoke the actual Windows overflow flyout through its UI Automation peer.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

internal static class NativeShellPanels
{
    const ushort WinKey = 0x5B;
    const uint KeyUp = 2, Extended = 1;
    // WinStartKey recognizes this marker: the click will not be interpreted as a single Win tap.
    static readonly UIntPtr Marker = new UIntPtr(0x4C44574E);

    [StructLayout(LayoutKind.Sequential)]
    struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputData
    {
        [FieldOffset(0)] public KeyInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse; // full native INPUT union alignment
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr Extra; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, [In] Input[] input, int size);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    internal static int InputSize { get { return Marshal.SizeOf(typeof(Input)); } }

    static Input Key(ushort code, uint flags)
    {
        return new Input { Type = 1, Data = new InputData { Keyboard = new KeyInput
            { Key = code, Flags = flags, Extra = Marker } } };
    }

    static bool Held(int key) { return (N.GetAsyncKeyState(key) & 0x8000) != 0; }

    static bool SendWinChord(ushort letter)
    {
        // Don't release a physical modifier that the user is holding.
        if (Held(0x5B) || Held(0x5C) || Held(0x10) || Held(0x11) || Held(0x12))
            return false;
        var input = new[] { Key(WinKey, Extended), Key(letter, 0), Key(letter, KeyUp), Key(WinKey, KeyUp | Extended) };
        uint sent = SendInput((uint)input.Length, input, InputSize);
        if (sent == input.Length) return true;
        // Partial success must not leave a key held.
        if (sent > 0)
        {
            var release = sent == 2
                ? new[] { Key(letter, KeyUp), Key(WinKey, KeyUp | Extended) }
                : new[] { Key(WinKey, KeyUp | Extended) };
            SendInput((uint)release.Length, release, InputSize);
        }
        Store.Log("native shell shortcut: SendInput sent " + sent + " of " + input.Length);
        return false;
    }

    // Win+B is used only when the user has chosen to keep the native taskbar
    // and Windows itself is keeping it auto-hidden. We never expose a full bar as fallback.
    public static bool FocusTray() { return SendWinChord(0x42); }

    static AutomationElement cachedOverflowButton;

    // Exact, deliberately conservative match: SystemTrayIcon is shared by every tray
    // icon, so never invoke an arbitrary first icon if the chevron isn't available.
    internal static bool IsOverflowControl(string id, string cls, string name)
    {
        if (id != "SystemTrayIcon" || cls != "SystemTray.NormalButton" || String.IsNullOrWhiteSpace(name))
            return false;
        switch (name.Trim())
        {
            case "Show hidden icons": case "Hide hidden icons":
            case "Показать скрытые значки": case "Скрыть скрытые значки":
            case "Ausgeblendete Symbole einblenden": case "Ausgeblendete Symbole ausblenden":
            case "Afficher les icônes masquées": case "Masquer les icônes masquées":
                return true;
            default: return false;
        }
    }

    static bool IsOverflowClass(string cls)
    {
        return cls == "NotifyIconOverflowWindow" || cls == "TopLevelWindowForOverflowXamlIsland" ||
               cls == "SystemTrayOverflowWindow";
    }

    public static bool IsTrayOverflowOpen()
    {
        bool visible = false;
        N.EnumWindows((h, l) =>
        {
            if (!IsOverflowClass(N.ClassOf(h)) || !N.IsWindowVisible(h)) return true;
            N.RECT r; int cloaked;
            if (!N.GetWindowRect(h, out r) || r.Width <= 0 || r.Height <= 0) return true;
            if (N.DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            visible = true;
            return false;
        }, IntPtr.Zero);
        return visible;
    }

    static bool WaitForOverflow(bool open, int ms)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            if (IsTrayOverflowOpen() == open) return true;
            Thread.Sleep(10);
        } while (sw.ElapsedMilliseconds < ms);
        return IsTrayOverflowOpen() == open;
    }

    static AutomationElement FindOverflowButton(IntPtr tray)
    {
        var root = AutomationElement.FromHandle(tray);
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon");
        foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, condition))
        {
            var c = item.Current;
            if (c.IsEnabled && IsOverflowControl(c.AutomationId, c.ClassName, c.Name)) return item;
        }
        return null;
    }

    static bool TryInvoke(AutomationElement target)
    {
        if (target == null) return false;
        try
        {
            var c = target.Current;
            object pattern;
            if (!c.IsEnabled || !IsOverflowControl(c.AutomationId, c.ClassName, c.Name) ||
                !target.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) return false;
            ((InvokePattern)pattern).Invoke();
            return true;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (COMException) { return false; }
    }

    // The Explorer overflow is an independent real popup window, including each app's
    // own mouse actions and context menu. Unlike restoring the taskbar, we don't change
    // its appbar state/work area. At most briefly reveal the primary taskbar so UIA can
    // access the exact chevron, invoke it and immediately hide the full bar again.
    // A watchdog also hides the temporary bar if a UIA provider stalls.
    public static bool SetTrayOverflow(bool open, bool hideTaskbar)
    {
        if (IsTrayOverflowOpen() == open) return true;
        if (TryInvoke(cachedOverflowButton)) return WaitForOverflow(open, 350);
        cachedOverflowButton = null;

        IntPtr primary = IntPtr.Zero;
        foreach (var h in Taskbar.Bars())
            if (N.ClassOf(h) == "Shell_TrayWnd") { primary = h; break; }
        if (primary == IntPtr.Zero) return false;

        var gate = new object();
        bool active = hideTaskbar, invoked = false;
        Timer watchdog = null;
        try
        {
            if (hideTaskbar)
            {
                // SW_SHOWNA avoids focusing the taskbar, and importantly does not
                // turn off auto-hide. Only use SW_HIDE in the dock's HideTaskbar mode.
                if (!N.IsWindowVisible(primary)) N.ShowWindow(primary, 8 /* SW_SHOWNA */);
                watchdog = new Timer(_ =>
                {
                    lock (gate) if (active && N.IsWindowVisible(primary)) N.ShowWindow(primary, 0 /* SW_HIDE */);
                }, null, 250, Timeout.Infinite);
                Thread.Sleep(35); // let the UIA provider expose the native control tree
            }
            else if (!N.IsWindowVisible(primary))
            {
                FocusTray(); Thread.Sleep(55);
            }
            if (IsTrayOverflowOpen() == open) return true;
            cachedOverflowButton = FindOverflowButton(primary);
            invoked = TryInvoke(cachedOverflowButton);
            // If Explorer needs time to create the independent flyout, allow only
            // a very short wait while the taskbar is present, then hide it regardless.
            if (invoked) WaitForOverflow(open, 120);
        }
        catch (Exception e) { Store.Log("tray overflow: " + e.Message); }
        finally
        {
            lock (gate)
            {
                active = false;
                if (hideTaskbar && N.IsWindowVisible(primary)) N.ShowWindow(primary, 0 /* SW_HIDE */);
            }
            if (watchdog != null) watchdog.Dispose();
        }
        return invoked && WaitForOverflow(open, 250);
    }

    // Win+N opens the actual Windows 11 Notification Center, not its Settings page.
    public static bool OpenNotifications() { return SendWinChord(0x4E); }

    internal static bool IsTrayClass(string cls)
    {
        return cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
               cls == "NotifyIconOverflowWindow" || cls == "TopLevelWindowForOverflowXamlIsland" ||
               cls == "SystemTrayOverflowWindow" || cls == "#32768";
    }

    static bool IsTrayWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        IntPtr root = GetAncestor(hwnd, 2 /* GA_ROOT */);
        if (root == IntPtr.Zero) root = hwnd;
        // Recognize separate popup menus and Explorer-owned overflow flyouts.
        for (int i = 0; root != IntPtr.Zero && i < 5; i++)
        {
            string cls = N.ClassOf(root);
            if (IsTrayClass(cls) && N.IsWindowVisible(root)) return true;
            if (cls == "XamlExplorerHostIslandWindow" || cls == "Windows.UI.Core.CoreWindow")
            {
                uint processId;
                N.GetWindowThreadProcessId(root, out processId);
                foreach (var bar in Taskbar.Bars())
                {
                    uint shellId;
                    N.GetWindowThreadProcessId(bar, out shellId);
                    if (processId != 0 && processId == shellId && N.IsWindowVisible(root)) return true;
                }
            }
            root = N.GetWindow(root, 4 /* GW_OWNER */);
        }
        return false;
    }

    // Keep Explorer's taskbar available while an icon, submenu or popup is in use.
    public static bool TrayHasFocus()
    {
        if (IsTrayWindow(N.GetForegroundWindow())) return true;
        N.POINT pointer;
        return N.GetCursorPos(out pointer) && IsTrayWindow(N.WindowFromPoint(pointer));
    }
}
