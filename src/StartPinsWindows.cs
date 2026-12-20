// Use the supported export cmdlet, not the private binary Start database.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal static class StartPinsWindows
{
    const string Prefix = @"shell:AppsFolder\";

    internal static List<string> Read()
    {
        string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(shell)) return new List<string>();
        string path = Path.Combine(Path.GetTempPath(), "LiquidDock-Start-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            string code = "$ErrorActionPreference='Stop'; Export-StartLayout -Path '" + path.Replace("'", "''") + "'";
            using (var p = Process.Start(new ProcessStartInfo(shell, "-NoLogo -NoProfile -NonInteractive -Command \"" + code + "\"")
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (p == null) return new List<string>();
                if (!p.WaitForExit(5500))
                {
                    try { p.Kill(); p.WaitForExit(700); } catch (InvalidOperationException) { }
                    return new List<string>();
                }
                if (p.ExitCode != 0 || !File.Exists(path) || new FileInfo(path).Length > (1 << 20)) return new List<string>();
            }
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) { Store.Log("Start pins export: " + e.Message); return new List<string>(); }
        finally { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    internal static List<string> Parse(string json)
    {
        var result = new List<string>();
        var data = new JavaScriptSerializer { MaxJsonLength = 1 << 20, RecursionLimit = 20 }.DeserializeObject(json) as Dictionary<string, object>;
        object items;
        var list = data != null && data.TryGetValue("pinnedList", out items) ? items as object[] : null;
        if (list == null) return result;
        foreach (var record in list.OfType<Dictionary<string, object>>().Take(160))
        {
            object v;
            if (record.TryGetValue("packagedAppId", out v) || record.TryGetValue("desktopAppId", out v))
            {
                var id = v as string;
                if (!string.IsNullOrWhiteSpace(id) && id.Length < 300 && id.IndexOfAny(new[] { '\\', '/', ':', '"', '\r', '\n' }) < 0)
                    result.Add(Prefix + id);
            }
            else if (record.TryGetValue("desktopAppLink", out v) && v is string)
            {
                string link = Environment.ExpandEnvironmentVariables((string)v);
                if (link.Length < 2048 && link.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(link))
                    result.Add(link);
            }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
