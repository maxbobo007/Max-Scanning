using System.Text;
using System.Text.RegularExpressions;

namespace MaxScanning.Uninstall;

/// <summary>
/// Works out each app's install folder. Order of evidence: InstallLocation → DisplayIcon → the uninstaller's own folder
/// → a name match under Program Files. Every candidate must pass <see cref="IsLegitimate"/> so a guess can never point
/// at Program Files itself, a profile folder, Windows, or a drive root.
/// </summary>
public static class LocationFinder
{
    /// <summary>Uninstallers that live outside the app (shared hosts). Their folder says nothing about the app.</summary>
    static readonly HashSet<string> SharedHostExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "msiexec.exe", "rundll32.exe", "steam.exe", "officeclicktorun.exe", "explorer.exe", "cmd.exe",
        "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "regsvr32.exe", "dism.exe",
    };

    /// <summary>Folder names that hold only the uninstaller; the app is one level up.</summary>
    static readonly HashSet<string> UninstallerDirNames = new(StringComparer.OrdinalIgnoreCase)
        { "uninstall", "uninst", "uninstaller", "_uninst", "__uninstaller", "unins", "uninstall information" };

    static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "of", "inc", "llc", "ltd", "corp", "corporation", "co", "gmbh", "company", "software",
        "technologies", "x64", "x86", "bit", "64bit", "32bit", "amd64", "win64", "win32", "edition", "version",
        "setup", "installer",
    };

    static readonly Regex Bracketed = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.Compiled);
    static readonly Regex DottedVersion = new(@"\bv?\d+(\.\d+)+\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex ArchWord = new(@"\b(x64|x86|amd64|arm64|win64|win32|64-bit|32-bit)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    sealed class Context
    {
        public readonly List<string> Protected = new();
        public readonly List<string> Blocked = new();   // prefixes whose files never identify an app folder
        public readonly List<string> SearchRoots = new();
        public readonly Dictionary<string, List<(string Path, string Norm)>> Children = new(StringComparer.OrdinalIgnoreCase);
    }

    static Context _shared;
    static Context Shared => _shared ??= BuildContext();

    /// <summary>True for a real, specific folder (not a root, Program Files, a profile folder, Windows, Temp ...).</summary>
    public static bool IsSpecificFolder(string dir) => IsLegitimate(dir, Shared);

    public static void ResolveAll(List<InstalledApp> apps)
    {
        var ctx = BuildContext();
        _shared = ctx;
        SteamLibrary.Reset();
        foreach (var a in apps)
        {
            if (a.IsStore) continue; // packages carry their own folder
            try { Resolve(a, ctx); } catch { a.Location = ""; a.LocationSource = LocationSource.None; }
        }

        // Windows Installer products with no recorded folder (or only a name guess): ask where their components went.
        var msi = apps.Where(a => a.IsMsi && a.ProductCode.Length > 0 && a.LocationSource is LocationSource.None or LocationSource.NameMatch).ToList();
        if (msi.Count > 0)
        {
            try
            {
                var files = MsiComponents.FilesOf(msi.Select(a => a.ProductCode));
                foreach (var a in msi)
                {
                    if (!files.TryGetValue(a.ProductCode, out var list)) continue;
                    var (folder, n) = MsiComponents.PickFolder(list, ctx.SearchRoots);
                    if (folder != null && IsLegitimate(folder, ctx)) Set(a, folder, LocationSource.MsiComponents, $"Windows Installer components ({n} files)");
                }
            }
            catch { }
        }

        // Several products resolving to one folder means it is a shared host (launcher, suite); flag it.
        foreach (var g in apps.Where(a => a.HasLocation).GroupBy(a => a.Location, StringComparer.OrdinalIgnoreCase))
            if (g.Count() > 1) foreach (var a in g) a.SharedLocation = true;
    }

    static Context BuildContext()
    {
        var c = new Context();
        string F(Environment.SpecialFolder f) { try { return Environment.GetFolderPath(f); } catch { return ""; } }
        string pf = F(Environment.SpecialFolder.ProgramFiles), pf86 = F(Environment.SpecialFolder.ProgramFilesX86);
        string local = F(Environment.SpecialFolder.LocalApplicationData), roaming = F(Environment.SpecialFolder.ApplicationData);
        string pdata = F(Environment.SpecialFolder.CommonApplicationData), win = F(Environment.SpecialFolder.Windows);
        string profile = F(Environment.SpecialFolder.UserProfile);
        string w6432 = Environment.GetEnvironmentVariable("ProgramW6432") ?? "";
        string localPrograms = local.Length > 0 ? Path.Combine(local, "Programs") : "";

        c.Protected.AddRange(new[]
        {
            pf, pf86, w6432, F(Environment.SpecialFolder.CommonProgramFiles), F(Environment.SpecialFolder.CommonProgramFilesX86),
            win, F(Environment.SpecialFolder.System), F(Environment.SpecialFolder.SystemX86), profile, local, roaming, pdata,
            localPrograms, F(Environment.SpecialFolder.Desktop), F(Environment.SpecialFolder.MyDocuments),
            F(Environment.SpecialFolder.StartMenu), F(Environment.SpecialFolder.CommonStartMenu), F(Environment.SpecialFolder.Programs),
            F(Environment.SpecialFolder.CommonPrograms), profile.Length > 0 ? Path.GetDirectoryName(profile) ?? "" : "",
            profile.Length > 0 ? Path.Combine(profile, "Downloads") : "", Environment.GetEnvironmentVariable("PUBLIC") ?? "",
        }.Where(p => p.Length > 0).Select(Norm));

        c.Blocked.AddRange(new[]
        {
            win, Path.GetTempPath(), pdata.Length > 0 ? Path.Combine(pdata, "Package Cache") : "",
            local.Length > 0 ? Path.Combine(local, "Package Cache") : "", local.Length > 0 ? Path.Combine(local, "Temp") : "",
            F(Environment.SpecialFolder.CommonProgramFiles), F(Environment.SpecialFolder.CommonProgramFilesX86),
            pf86.Length > 0 ? Path.Combine(pf86, "InstallShield Installation Information") : "",
            pf.Length > 0 ? Path.Combine(pf, "InstallShield Installation Information") : "",
        }.Where(p => p.Length > 0).Select(Norm));

        foreach (var r in new[] { pf, pf86, w6432, localPrograms })
            if (r.Length > 0 && !c.SearchRoots.Contains(Norm(r), StringComparer.OrdinalIgnoreCase)) c.SearchRoots.Add(Norm(r));
        return c;
    }

    static void Resolve(InstalledApp a, Context c)
    {
        // 1. InstallLocation as recorded by the installer
        string loc = CleanPath(a.InstallLocationRaw);
        if (loc.Length > 0 && File.Exists(loc)) loc = Path.GetDirectoryName(loc) ?? "";
        if (IsLegitimate(loc, c)) { Set(a, loc, LocationSource.InstallLocation, "InstallLocation"); return; }

        // 1b. Steam games uninstall through steam.exe; their folder is in the app manifest
        if (SteamLibrary.Find(a) is { } steam && IsLegitimate(steam.Folder, c))
        {
            Set(a, steam.Folder, LocationSource.SteamManifest, "Steam appmanifest");
            if (a.EstimatedBytes <= 0) a.EstimatedBytes = steam.Bytes;
            return;
        }

        // 2. DisplayIcon usually points at the main executable
        string icon = ExePath(a.DisplayIcon);
        if (icon.Length > 0 && !IsBlocked(icon, c) && !SharedHostExes.Contains(Path.GetFileName(icon)) && File.Exists(icon))
        {
            string d = UpFromUninstallerDir(Path.GetDirectoryName(icon) ?? "");
            if (IsLegitimate(d, c)) { Set(a, d, LocationSource.DisplayIcon, "DisplayIcon " + icon); return; }
        }

        // 3. The uninstaller's own folder, unless it is a shared host (msiexec, steam.exe, ClickToRun ...)
        string un = ExePath(a.UninstallString.Length > 0 ? a.UninstallString : a.QuietUninstallString);
        if (un.Length > 0 && !IsBlocked(un, c) && !SharedHostExes.Contains(Path.GetFileName(un)) && File.Exists(un))
        {
            string d = UpFromUninstallerDir(Path.GetDirectoryName(un) ?? "");
            if (IsLegitimate(d, c)) { Set(a, d, LocationSource.UninstallString, "UninstallString " + un); return; }
        }

        // 4. Name match under Program Files / LocalAppData\Programs (no substring matching: whole-name or token-prefix only)
        var (path, why) = MatchByName(a, c);
        if (path != null && IsLegitimate(path, c)) Set(a, path, LocationSource.NameMatch, why);
    }

    static void Set(InstalledApp a, string dir, LocationSource s, string evidence)
    {
        a.Location = Norm(dir); a.LocationSource = s; a.LocationEvidence = evidence;
    }

    // ------------------------------------------------------------------ path helpers

    static string Norm(string p)
    {
        try { p = Path.GetFullPath(p); } catch { }
        return p.Length > 3 ? p.TrimEnd('\\', '/') : p;
    }

    static string CleanPath(string s)
    {
        s = (s ?? "").Trim().Trim('"').Trim();
        if (s.Length == 0) return "";
        s = Environment.ExpandEnvironmentVariables(s);
        if (s.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "";
        return Norm(s);
    }

    /// <summary>Executable path from a command line or icon spec: handles quotes, ",index" suffixes and unquoted paths with spaces.</summary>
    public static string ExePath(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
        if (cmd.Length == 0) return "";
        if (cmd[0] == '"')
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? CleanPath(cmd[1..end]) : "";
        }
        int comma = cmd.LastIndexOf(',');
        if (comma > 0 && int.TryParse(cmd[(comma + 1)..].Trim(), out _)) cmd = cmd[..comma].Trim(); // icon index
        if (File.Exists(cmd)) return CleanPath(cmd);
        // unquoted path with spaces: grow the prefix until it names a file
        int i = 0;
        while ((i = cmd.IndexOf(' ', i + 1)) > 0)
        {
            string head = cmd[..i];
            if (head.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(head)) return CleanPath(head);
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? CleanPath(cmd[..(exe + 4)]) : CleanPath(cmd.Split(' ')[0]);
    }

    static string UpFromUninstallerDir(string dir)
    {
        if (dir.Length == 0) return "";
        return UninstallerDirNames.Contains(Path.GetFileName(dir)) ? Path.GetDirectoryName(dir) ?? "" : dir;
    }

    static bool IsUnder(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        (path.Length > root.Length && path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && (path[root.Length] == '\\' || root.EndsWith('\\')));

    static bool IsBlocked(string path, Context c) => c.Blocked.Any(b => IsUnder(Norm(path), b));

    /// <summary>A real, specific folder: exists, not a drive root, not a well-known shared folder, not inside Windows.</summary>
    static bool IsLegitimate(string dir, Context c)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        dir = Norm(dir);
        if (!Directory.Exists(dir)) return false;
        string root = Path.GetPathRoot(dir) ?? "";
        if (dir.Length <= root.Length || dir.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
        if (c.Protected.Any(p => p.Equals(dir, StringComparison.OrdinalIgnoreCase))) return false;
        if (IsBlocked(dir, c)) return false;
        return true;
    }

    // ------------------------------------------------------------------ name matching

    /// <summary>Lower-case letters and digits only, with bracketed text, dotted versions and architecture words removed.</summary>
    public static string Normalize(string s)
    {
        s = ArchWord.Replace(DottedVersion.Replace(Bracketed.Replace(s ?? "", " "), " "), " ");
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s) if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    public static List<string> Tokens(string s)
    {
        s = ArchWord.Replace(DottedVersion.Replace(Bracketed.Replace(s ?? "", " "), " "), " ");
        var list = new List<string>();
        var sb = new StringBuilder();
        void Flush() { if (sb.Length > 0) { var t = sb.ToString(); if (!GenericWords.Contains(t)) list.Add(t); sb.Clear(); } }
        foreach (char ch in s) { if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch)); else if (ch is ' ' or '-' or '_' or '.' or ',') Flush(); }
        Flush();
        return list;
    }

    /// <summary>Score how well a folder name fits an app name. 0 = no match. Never matches a mere substring.</summary>
    public static double NameScore(string dirNorm, List<string> tokens, string fullNorm)
    {
        if (dirNorm.Length < 3 || tokens.Count == 0) return 0;
        if (dirNorm == fullNorm) return 1.0;
        var sb = new StringBuilder();
        foreach (var t in tokens)
        {
            sb.Append(t);
            if (sb.Length >= 4 && sb.ToString() == dirNorm) return 0.9;
        }
        if (dirNorm.Length >= 5 && fullNorm.Length >= 5)
        {
            double sim = 1.0 - (double)Levenshtein(dirNorm, fullNorm) / Math.Max(dirNorm.Length, fullNorm.Length);
            if (sim >= 0.85) return sim * 0.85;
        }
        return 0;
    }

    static (string, string) MatchByName(InstalledApp a, Context c)
    {
        var tokens = Tokens(a.Name);
        string full = string.Concat(tokens);
        var pubTokens = Tokens(a.Publisher);
        string pubNorm = string.Concat(pubTokens);
        var rest = tokens.Where(t => !pubTokens.Contains(t)).ToList();
        string restNorm = string.Concat(rest);

        string best = null, why = null; double bestScore = 0; bool tie = false;
        void Consider(string path, double score, string reason)
        {
            if (score <= 0) return;
            if (score > bestScore + 1e-9) { best = path; bestScore = score; why = reason; tie = false; }
            else if (Math.Abs(score - bestScore) < 1e-9 && !string.Equals(best, path, StringComparison.OrdinalIgnoreCase)) tie = true;
        }

        foreach (var root in c.SearchRoots)
        {
            foreach (var (path, norm) in ChildrenOf(root, c))
            {
                Consider(path, NameScore(norm, tokens, full), "name match");
                // Publisher folder (Program Files\Google\Chrome): match the rest of the name inside it
                if (pubNorm.Length >= 3 && (norm == pubNorm || (pubTokens.Count > 0 && norm == pubTokens[0])) && rest.Count > 0)
                    foreach (var (sub, subNorm) in ChildrenOf(path, c))
                        Consider(sub, NameScore(subNorm, rest, restNorm) * 0.95, "name match under publisher folder");
            }
        }
        return tie ? (null, null) : (best, why);
    }

    static List<(string, string)> ChildrenOf(string dir, Context c)
    {
        if (c.Children.TryGetValue(dir, out var list)) return list;
        list = new List<(string, string)>();
        try
        {
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                list.Add((d, Normalize(Path.GetFileName(d))));
            }
        }
        catch { }
        c.Children[dir] = list;
        return list;
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
