// Optional Win-tap replacement. Chords are passed through unchanged; no keys are recorded.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

internal sealed class WinTapState
{
    int held;
    bool tap;
    internal bool Update(uint key, bool up, bool modifiers)
    {
        int bit = key == 0x5B ? 1 : key == 0x5C ? 2 : 0;
        if (bit == 0) { if (held != 0) tap = false; return false; }
        if (!up)
        {
            if ((held & bit) != 0) return false;
            tap = held == 0 && !modifiers;
            held |= bit;
            return false;
        }
        bool open = held == bit && tap && !modifiers;
        held &= ~bit;
        tap = false;
        return open;
    }
}

internal sealed class WinStartKey : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const uint KeyUp = 2, Extended = 1;
    const ushort MaskKey = 0xE8; // Unassigned VK used solely to consume the OS's Win-tap gesture.
    static readonly UIntPtr Marker = new UIntPtr(0x4C44574E);
    readonly Dispatcher dispatcher;
    readonly Action open;
    readonly HookProc callback;
    readonly WinTapState state = new WinTapState();
    readonly Input[] leftMask = Mask(0x5B), rightMask = Mask(0x5C);
    static readonly int InputSize = Marshal.SizeOf(typeof(Input));
    readonly ManualResetEventSlim ready = new ManualResetEventSlim(false);
    volatile Dispatcher hookDispatcher;
    volatile bool active, disposed;
    IntPtr hook;

    [StructLayout(LayoutKind.Sequential)]
    struct HookData { public uint Key, Scan, Flags, Time; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputData
    {
        [FieldOffset(0)] public KeyInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse; // Size/alignment of the full Win32 INPUT union.
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public UIntPtr Extra; }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UnhookWindowsHookEx(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string moduleName);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, [In] Input[] input, int size);

    internal WinStartKey(Dispatcher ui, Action openStart)
    {
        dispatcher = ui; open = openStart;
        callback = Receive;
        // Windows may silently remove a timed-out keyboard hook. Never host it on the
        // UI dispatcher, which also loads icons, measures the launcher and animates the dock.
        var thread = new Thread(RunHook) { Name = "Liquid Dock Win tap", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(600);
    }

    void RunHook()
    {
        var pump = Dispatcher.CurrentDispatcher;
        hookDispatcher = pump;
        try
        {
            if (!disposed)
                hook = SetWindowsHookEx(WH_KEYBOARD_LL, callback, GetModuleHandle(null), 0);
            active = hook != IntPtr.Zero;
            ready.Set();
            if (active && !disposed) Dispatcher.Run();
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            active = false;
            ready.Set();
            GC.KeepAlive(callback);
        }
    }

    internal bool Active { get { return active && !disposed; } }

    static bool Held(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

    IntPtr Receive(int code, IntPtr message, IntPtr data)
    {
        if (code < 0 || disposed) return CallNextHookEx(hook, code, message, data);
        var e = (HookData)Marshal.PtrToStructure(data, typeof(HookData));
        if (!e.Extra.Equals(Marker))
        {
            bool win = e.Key == 0x5B || e.Key == 0x5C;
            bool mods = win && (Held(0x10) || Held(0x11) || Held(0x12) || Held(e.Key == 0x5B ? 0x5C : 0x5B));
            if (state.Update(e.Key, (e.Flags & 0x80) != 0, mods) && !dispatcher.HasShutdownStarted)
            {
                // Preserve the real Win-down and finish its key-up after a harmless mask key.
                // If Windows rejects the synthetic input (e.g. UIPI), allow the original Win-up.
                var input = e.Key == 0x5B ? leftMask : rightMask;
                if (SendInput((uint)input.Length, input, InputSize) == input.Length)
                {
                    dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (Active) open(); }));
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }

    static Input Key(ushort code, uint flags)
    { return new Input { Type = 1, Data = new InputData { Keyboard = new KeyInput { Key = code, Flags = flags, Extra = Marker } } }; }

    static Input[] Mask(ushort key)
    { return new[] { Key(MaskKey, 0), Key(MaskKey, KeyUp), Key(key, KeyUp | Extended) }; }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var pump = hookDispatcher;
        if (pump != null && !pump.HasShutdownStarted) pump.BeginInvokeShutdown(DispatcherPriority.Send);
    }
}
