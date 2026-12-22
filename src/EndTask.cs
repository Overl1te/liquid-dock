// End Task is only reachable from a user-confirmed click in the dock.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Security.Principal;
using System.Threading.Tasks;

internal static class EndTask
{
    internal sealed class Target
    {
        public readonly uint Pid;
        public readonly long Started;
        public readonly string Image;
        public Target(uint pid, long started, string image) { Pid = pid; Started = started; Image = image; }
    }

    sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Handle() : base(true) { }
        protected override bool ReleaseHandle() { return CloseHandle(handle); }
    }

    const uint Query = 0x1000, Kill = 0x0001;
    static readonly uint OwnPid = (uint)Process.GetCurrentProcess().Id;
    static readonly uint OwnSession = (uint)Process.GetCurrentProcess().SessionId;
    static readonly HashSet<string> SharedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "wininit", "lsass", "services", "smss", "System", "Registry",
        "svchost", "ApplicationFrameHost", "RuntimeBroker", "ShellExperienceHost", "ShellHost",
        "StartMenuExperienceHost", "sihost", "SearchHost", "SearchApp", "TextInputHost", "LogonUI",
        "Secure System", "SecurityHealthService", "MsMpEng", "SecurityHealthSystray", "taskmgr", "argus-service",
        "conhost", "OpenConsole", "dllhost", "fontdrvhost", "audiodg", "spoolsv", "ctfmon"
    };

    [DllImport("kernel32.dll", SetLastError = true)] static extern Handle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessTimes(Handle h, out long started, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsProcessCritical(Handle h, out bool critical);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(Handle h, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(Handle h, uint exitCode);

    static bool EligiblePid(uint pid)
    {
        uint session;
        return pid > 4 && pid != OwnPid && OwnSession != 0 && ProcessIdToSessionId(pid, out session) && session == OwnSession;
    }

    static Target Identity(Handle handle, uint pid)
    {
        if (handle == null || handle.IsInvalid) return null;
        bool critical;
        long started, exited, kernel, user;
        if (!IsProcessCritical(handle, out critical) || critical || !GetProcessTimes(handle, out started, out exited, out kernel, out user) || exited != 0) return null;
        int length = 32768;
        var path = new StringBuilder(length);
        if (!QueryFullProcessImageName(handle, 0, path, ref length) || length == 0) return null;
        string image = path.ToString();
        return new Target(pid, started, image);
    }

    static Target Read(Handle handle, uint pid)
    {
        var t = Identity(handle, pid);
        return t != null && !SharedHosts.Contains(Path.GetFileNameWithoutExtension(t.Image)) ? t : null;
    }

    internal static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(Handle process, uint access, out IntPtr token);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(Handle process, uint timeout);

    static uint ShellPid()
    {
        uint pid;
        return N.GetWindowThreadProcessId(GetShellWindow(), out pid) == 0 ? 0 : pid;
    }

    static Target ShellIdentity(Handle process, uint pid)
    {
        var t = Identity(process, pid);
        IntPtr token;
        if (t == null || !Explorer.Equals(t.Image, StringComparison.OrdinalIgnoreCase) ||
            !OpenProcessToken(process, 8, out token)) return null;
        try
        {
            using (var shell = new WindowsIdentity(token))
            using (var self = WindowsIdentity.GetCurrent())
                return self.User != null && self.User.Equals(shell.User) && ShellPid() == pid ? t : null;
        }
        finally { CloseHandle(token); }
    }

    internal static Target CurrentShell()
    {
        uint pid = ShellPid();
        if (!EligiblePid(pid)) return null;
        using (var h = OpenProcess(Query, false, pid)) return ShellIdentity(h, pid);
    }

    internal static bool SameShell(Target expected, Target actual)
    {
        return expected != null && actual != null && actual.Pid == expected.Pid && actual.Started == expected.Started &&
            Explorer.Equals(expected.Image, StringComparison.OrdinalIgnoreCase) && Explorer.Equals(actual.Image, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<bool> Recover(Func<bool> ready, Func<bool> start, Func<Task> delay)
    {
        for (int i = 0; i < 40; i++)
        {
            if (ready()) return true;
            if (i == 12 && !start()) return false; // give Windows time to restore its shell first
            await delay().ConfigureAwait(false);
        }
        return ready();
    }

    internal static async Task<bool> RestartShell(Target expected)
    {
        if (expected == null || !EligiblePid(expected.Pid) || !File.Exists(Explorer)) return false;
        using (var self = WindowsIdentity.GetCurrent())
            if (new WindowsPrincipal(self).IsInRole(WindowsBuiltInRole.Administrator)) return false;
        using (var h = OpenProcess(Query | Kill | 0x100000, false, expected.Pid))
        {
            if (!SameShell(expected, ShellIdentity(h, expected.Pid)) || !TerminateProcess(h, 0)) return false;
            await Task.Run(() => WaitForSingleObject(h, 5000)).ConfigureAwait(false);
        }
        return await Recover(() => {
            var current = CurrentShell();
            return current != null && !SameShell(expected, current);
        }, () => {
            if (ShellPid() != 0) return true;
            using (var p = Process.Start(new ProcessStartInfo(Explorer) { UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(Explorer) })) return p != null;
        }, () => Task.Delay(250)).ConfigureAwait(false);
    }

    internal static List<Target> ForWindows(IEnumerable<IntPtr> windows)
    {
        var result = new List<Target>();
        var seen = new HashSet<uint>();
        foreach (IntPtr window in windows)
        {
            uint pid;
            if (window == IntPtr.Zero || N.GetWindowThreadProcessId(window, out pid) == 0 ||
                !seen.Add(pid) || !EligiblePid(pid)) continue;
            using (var handle = OpenProcess(Query, false, pid))
            {
                var identity = Read(handle, pid);
                if (identity != null) result.Add(identity);
            }
        }
        return result;
    }

    // Open once with the required rights and verify identity on that exact handle before ending it.
    // An exit and subsequent PID reuse cannot redirect a confirmed action to a different process.
    internal static bool TryEnd(Target target)
    {
        if (target == null || !EligiblePid(target.Pid)) return false;
        using (var handle = OpenProcess(Query | Kill, false, target.Pid))
        {
            var identity = Read(handle, target.Pid);
            return identity != null && identity.Started == target.Started &&
                string.Equals(identity.Image, target.Image, StringComparison.OrdinalIgnoreCase) && TerminateProcess(handle, 1);
        }
    }
}
