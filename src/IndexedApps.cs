using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.IO;
using System.Linq;

internal static class IndexedApps
{
    internal static string Term(string input)
    {
        string term = (input ?? "").Trim();
        if (term.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) term = term.Substring(0, term.Length - 4).TrimEnd();
        // Search only executable names. Never put query syntax or wildcard characters into SQL.
        return term.Length >= 2 && term.Length <= 64 &&
            term.All(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '.') ? term : null;
    }

    internal static string LocalExecutable(string url)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || !uri.IsFile || uri.IsUnc ||
            uri.Host.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
        string path = uri.LocalPath;
        if (path.Length < 7 || !char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.IndexOf(':', 2) >= 0 || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return path;
    }

    internal static List<LaunchEntry> Find(string input)
    {
        var results = new List<LaunchEntry>();
        string term = Term(input);
        if (term == null) return results;
        try
        {
            using (var connection = new OleDbConnection("Provider=Search.CollatorDSO.1;Extended Properties='Application=Windows';"))
            {
                connection.Open();
                using (var query = connection.CreateCommand())
                {
                    query.CommandTimeout = 3;
                    query.CommandText = "SELECT TOP 24 System.ItemUrl FROM SYSTEMINDEX WHERE scope='file:' " +
                        "AND System.FileExtension='.exe' AND System.FileName LIKE '" + term + "%' ORDER BY System.FileName ASC";
                    using (var rows = query.ExecuteReader())
                        while (rows.Read())
                        {
                            string path = rows.IsDBNull(0) ? null : LocalExecutable(rows.GetString(0));
                            if (path == null || !File.Exists(path)) continue;
                            var drive = new DriveInfo(path.Substring(0, 3));
                            if (drive.DriveType != DriveType.Fixed) continue;
                            results.Add(new LaunchEntry(Path.GetFileNameWithoutExtension(path), path));
                        }
                }
            }
        }
        catch (OleDbException) { }
        catch (InvalidOperationException) { }
        catch (NotSupportedException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return results.Where(x => x.Name.StartsWith(term, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(x => string.Equals(x.Name, term, StringComparison.CurrentCultureIgnoreCase))
            .GroupBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.First()).Take(12).ToList();
    }
}
