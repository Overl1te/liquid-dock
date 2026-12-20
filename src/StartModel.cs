using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

public sealed class StartFolder
{
    public string Id = Guid.NewGuid().ToString("N");
    public string Name = "";
    public List<string> Targets = new List<string>();
}

internal static class StartModel
{
    internal const string Productivity = "Productivity", Tools = "System tools", Dev = "Developer tools",
        Media = "Media", Games = "Games", Internet = "Internet and communication", Other = "Other";
    internal static readonly string[] Categories = { Productivity, Internet, Tools, Dev, Media, Games, Other };

    internal static void Normalize(Settings s)
    {
        s.StartPins = CleanTargets(s.StartPins, 160);
        s.StartCustomApps = CleanTargets(s.StartCustomApps, 80).Where(IsCustomAppPath).ToList();
        s.StartRecent = CleanTargets(s.StartRecent, 32);
        s.StartFolders = (s.StartFolders ?? new List<StartFolder>())
            .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Name))
            .Take(24).ToList();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in s.StartFolders)
        {
            if (string.IsNullOrWhiteSpace(f.Id) || !ids.Add(f.Id)) { f.Id = Guid.NewGuid().ToString("N"); ids.Add(f.Id); }
            f.Name = f.Name.Trim();
            if (f.Name.Length > 45) f.Name = f.Name.Substring(0, 45);
            f.Targets = CleanTargets(f.Targets, 120);
        }
    }

    static List<string> CleanTargets(List<string> targets, int limit)
    {
        return (targets ?? new List<string>()).Where(t => !string.IsNullOrWhiteSpace(t) && t.Length < 2048)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
    }

    internal static string Category(LaunchEntry entry)
    {
        string value = (entry.Name + " " + entry.Target).ToLowerInvariant();
        Func<string[], bool> includes = words => words.Any(w => value.IndexOf(w, StringComparison.Ordinal) >= 0);
        if (includes(new[] { "visual studio", "vscode", "codex", "git", "developer", "docker", "terminal", "powershell", "python", "jetbrains", "android studio", "средства разработ" })) return Dev;
        if (includes(new[] { "steam", "xbox", "game", "solitaire", "epic", "gog", "игр", "silver palace" })) return Games;
        if (includes(new[] { "firefox", "chrome", "chromium", "edge", "браузер", "telegram", "whatsapp", "discord", "teams", "outlook", "thunderbird", "mail", "vpn", "signal" })) return Internet;
        if (includes(new[] { "player", "photos", "фото", "music", "музык", "obs ", "obs studio", "davin", "vlc", "spotify", "paint", "аудио", "video" })) return Media;
        if (includes(new[] { "accessories", "system tools", "settings", "параметр", "проводник", "explorer", "calculator", "калькулятор", "argus", "диспетчер", "windows tools", "security", "защит", "control panel" })) return Tools;
        if (includes(new[] { "word", "excel", "office", "powerpoint", "notepad", "блокнот", "onenote", "notion", "chatgpt", "calendar", "календар", "pdf", "writer", "libreoffice" })) return Productivity;
        return Other;
    }

    internal static bool IsCustomAppPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length >= 2048 || path.Length < 4 ||
            !char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ImportWindowsPins(Settings profile, IEnumerable<string> system)
    {
        if (profile.StartWindowsPinsImported) return false;
        var matching = CleanTargets(system.ToList(), 160);
        if (matching.Count == 0) return false;
        profile.StartPins = CleanTargets(matching.Concat(profile.StartPins).ToList(), 160);
        profile.StartPinsConfigured = true;
        profile.StartWindowsPinsImported = true;
        return true;
    }

    internal static bool MovePin(Settings s, string source, string target, bool after)
    {
        int i = s.StartPins.FindIndex(p => string.Equals(p, source, StringComparison.OrdinalIgnoreCase));
        int j = s.StartPins.FindIndex(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || j < 0 || i == j) return false;
        int insert = j + (after ? 1 : 0) - (i < j ? 1 : 0);
        if (insert == i) return false;
        var value = s.StartPins[i]; s.StartPins.RemoveAt(i); s.StartPins.Insert(insert, value);
        return true;
    }

    internal static void TogglePin(Settings s, string target)
    {
        s.StartPinsConfigured = true;
        var exists = s.StartPins.Any(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        if (exists) s.StartPins.RemoveAll(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        else if (s.StartPins.Count < 160) s.StartPins.Add(target);
    }

    internal static void Record(Settings s, string target)
    {
        s.StartRecent.RemoveAll(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase));
        s.StartRecent.Insert(0, target);
        if (s.StartRecent.Count > 32) s.StartRecent.RemoveRange(32, s.StartRecent.Count - 32);
    }

    internal static StartFolder NewFolder(Settings s, string name)
    {
        string clean = (name ?? "").Trim();
        if (clean.Length == 0 || clean.Length > 45 || s.StartFolders.Count >= 24) return null;
        var folder = new StartFolder { Name = clean };
        s.StartFolders.Add(folder);
        return folder;
    }

    internal static bool AddToFolder(StartFolder folder, string target)
    {
        if (folder == null || string.IsNullOrWhiteSpace(target) || folder.Targets.Count >= 120 ||
            folder.Targets.Any(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase))) return false;
        folder.Targets.Add(target);
        return true;
    }

    internal static List<LaunchEntry> RecentDocuments()
    {
        try
        {
            string path = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return new List<LaunchEntry>();
            return new DirectoryInfo(path).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(10)
                .Select(f => new LaunchEntry(Path.GetFileNameWithoutExtension(f.Name), f.FullName)).ToList();
        }
        catch (IOException) { return new List<LaunchEntry>(); }
        catch (UnauthorizedAccessException) { return new List<LaunchEntry>(); }
    }
}
