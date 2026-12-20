using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

internal static class StartActions
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool LockWorkStation();

    // Fields from SYSTEM_POWER_CAPABILITIES; reserve the full native buffer beyond the fields we consume.
    [StructLayout(LayoutKind.Explicit, Size = 128)]
    struct PowerCapabilities
    {
        [FieldOffset(6)] public byte SystemS4;
        [FieldOffset(8)] public byte HiberFilePresent;
    }

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool GetPwrCapabilities(out PowerCapabilities capabilities);

    internal static bool CanHibernate()
    {
        PowerCapabilities info;
        return GetPwrCapabilities(out info) && info.SystemS4 != 0 && info.HiberFilePresent != 0;
    }

    internal static bool RequiresConfirmation(string id)
    {
        return id == "signout" || id == "sleep" || id == "hibernate" || id == "restart" || id == "shutdown";
    }

    internal static bool Invoke(string id, bool confirmed)
    {
        if (RequiresConfirmation(id) && !confirmed) return false;
        try
        {
            switch (id)
            {
                case "account": return OpenSettings("ms-settings:yourinfo");

                case "lock":
                case "switch": return LockWorkStation(); // Windows owns account selection and authentication.
                case "signout": return RunShutdown("/l");
                case "sleep": return System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
                case "hibernate": return CanHibernate() && System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Hibernate, false, false);
                case "restart": return RunShutdown("/r /t 0");
                case "shutdown": return RunShutdown("/s /t 0");
                default: return false;
            }
        }
        catch (Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static bool OpenSettings(string uri)
    {
        using (var result = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })) { }
        return true; // The Shell may reuse an already-open Settings process.
    }

    static bool RunShutdown(string arguments)
    {
        string executable = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        using (var p = Process.Start(new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true }))
            return p != null && (!p.WaitForExit(700) || p.ExitCode == 0);
    }
}
