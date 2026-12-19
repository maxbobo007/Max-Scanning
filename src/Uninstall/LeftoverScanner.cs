using Microsoft.Win32;

namespace MaxScanning.Uninstall;

public enum LeftoverKind { Folder, File, RegistryKey, RegistryValue }

/// <summary>Something an uninstalled (or force-removed) program left behind.</summary>
public sealed class Leftover
{
    public LeftoverKind Kind { get; set; }
    /// <summary>File system path, or a full registry key path such as HKEY_CURRENT_USER\Software\Foo.</summary>
    public string Path { get; set; } = "";
    public string ValueName { get; set; } = "";       // RegistryValue only
    public bool Wow32 { get; set; }                   // registry: 32-bit view (WOW6432Node)
    public long Bytes { get; set; }
    /// <summary>3 = points into the program's own folder; 2 = exact name match; 1 = looser name match (not preselected).</summary>
    public int Confidence { get; set; }
    public string Reason { get; set; } = "";
    public bool Selected { get; set; }

    public bool IsRegistry => Kind is LeftoverKind.RegistryKey or LeftoverKind.RegistryValue;
    public string Display => (Kind == LeftoverKind.RegistryValue ? Path + "  →  " + ValueName : Path) + (Wow32 ? "  (32-bit)" : "");
}

/// <summary>
/// Finds leftovers, files first then registry. Matching is deliberately strict: a folder or key is only proposed when it
/// points into the program's own install folder or its name equals the program's name; anything that also fits a
/// program that is still installed is left alone.
/// </summary>
public static class LeftoverScanner
{
    static readonly HashSet<string> NeverKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "classes", "policies", "wow6432node", "clients", "registeredapplications", "windows", "odbc",
        "intel", "amd", "nvidia", "nvidiacorporation", "realtek", "dell", "hp", "lenovo", "khronos", "wow64",
        "packages", "programs", "temp", "packagecache", "virtualstore", "crashdumps", "d3dscache", "comms", "history",
        "applicationdata", "publishers", "apps", "google", "mozilla", "adobe", "apple", "oracle", "java", "sun",
        "python", "nodejs", "npm", "nuget", "dotnet", "steam", "valve", "epicgames", "tencent", "netease", "baidu", "alibaba",
    };

    static readonly HashSet<string> SystemKeys = new(StringComparer.OrdinalIgnoreCase)
        { "Microsoft", "Classes", "Policies", "WOW6432Node", "Clients", "RegisteredApplications", "Windows", "ODBC" };

    /// <summary>NeverKeys in normalized form (letters and digits only), for folder and key names alike.</summary>
    static readonly HashSet<string> NeverNames = new(NeverKeys.Select(LocationFinder.Normalize), StringComparer.Ordinal);

    static readonly HashSet<string> GenericLeaves = new(StringComparer.OrdinalIgnoreCase)
        { "app", "bin", "program", "programs", "current", "client", "application", "files", "data", "x64", "x86", "common", "main" };

    sealed class Id
    {
        public InstalledApp App;
        public List<string> Tokens, Rest, PubTokens;
        public string Full, RestNorm, PubNorm, LocLeaf, Location;

        public Id(InstalledApp a)
        {
            App = a;
            Tokens = LocationFinder.Tokens(a.Name);
            Full = string.Concat(Tokens);
            PubTokens = LocationFinder.Tokens(a.Publisher);
            PubNorm = string.Concat(PubTokens);
            Rest = Tokens.Where(t => !PubTokens.Contains(t)).ToList();
            RestNorm = string.Concat(Rest);
            Location = a.HasLocation ? a.Location.TrimEnd('\\') : "";
            string leaf = LocationFinder.Normalize(System.IO.Path.GetFileName(Location));
            LocLeaf = leaf.Length >= 4 && !GenericLeaves.Contains(leaf) ? leaf : "";
        }

        /// <summary>2 = the name is the program's name; 1 = a token-prefix fit ("Foo" for "Foo Bar Studio"); 0 = no.</summary>
        public int Match(string name)
        {
            string n = LocationFinder.Normalize(name);
            if (n.Length < 3 || NeverNames.Contains(n)) return 0;
            if (n == Full || (LocLeaf.Length > 0 && n == LocLeaf) || (RestNorm.Length >= 4 && n == RestNorm)) return 2;
            if (PubNorm.Length > 0 && (n == PubNorm || PubTokens.Contains(n))) return 0; // the publisher's folder, not the program's
            if (LocationFinder.NameScore(n, Tokens, Full) >= 0.9) return 1;
            if (Rest.Count > 0 && Rest.Count < Tokens.Count && LocationFinder.NameScore(n, Rest, RestNorm) >= 0.9) return 1;
            return 0;
        }

        public bool IsPublisher(string name)
        {
            string n = LocationFinder.Normalize(name);
            return PubNorm.Length >= 3 && (n == PubNorm || (PubTokens.Count > 0 && PubTokens[0].Length >= 3 && n == PubTokens[0]));
        }

        public bool Owns(string path) => Location.Length > 0 && IsUnder(path, Location);
    }

    public static List<Leftover> Scan(InstalledApp app, IEnumerable<InstalledApp> stillInstalled, bool includeUninstallEntry, CancellationToken ct = default)
    {
        var me = new Id(app);
        var others = stillInstalled.Where(o => !SameApp(o, app)).Select(o => new Id(o)).ToList();
        var found = new List<Leftover>();
        bool sharedWithOthers = app.HasLocation && others.Any(o => o.Location.Length > 0 && (IsUnder(o.Location, me.Location) || IsUnder(me.Location, o.Location)));
        bool trustLocation = app.HasLocation && !sharedWithOthers && app.LocationSource != LocationSource.NameMatch;

        bool Conflicts(string path, string name)
        {
            foreach (var o in others)
            {
                if (path != null && o.Location.Length > 0 && (IsUnder(o.Location, path) || IsUnder(path, o.Location))) return true;
                if (name != null && (o.Match(name) > 0 || o.IsPublisher(name))) return true;
            }
            return false;
        }

        // ---- files: install folder
        if (app.HasLocation && !app.IsStore && !sharedWithOthers && Directory.Exists(app.Location) && LocationFinder.IsSpecificFolder(app.Location))
            Add(found, LeftoverKind.Folder, app.Location, trustLocation ? 3 : 1, "Install folder");

        // ---- files: per-user and machine data folders
        string F(Environment.SpecialFolder f) { try { return Environment.GetFolderPath(f); } catch { return ""; } }
        string local = F(Environment.SpecialFolder.LocalApplicationData);
        var dataRoots = new[]
        {
            F(Environment.SpecialFolder.ApplicationData), local,
            local.Length > 0 ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(local) ?? "", "LocalLow") : "",
            F(Environment.SpecialFolder.CommonApplicationData),
        }.Where(r => r.Length > 0 && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var root in dataRoots)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var dir in SafeDirs(root))
            {
                string name = System.IO.Path.GetFileName(dir);
                int m = me.Match(name);
                if (m > 0 && !Conflicts(dir, name)) { Add(found, LeftoverKind.Folder, dir, m, "Name match in " + System.IO.Path.GetFileName(root)); continue; }
                if (me.IsPublisher(name) && me.Rest.Count > 0 && !SystemKeys.Contains(name))
                    foreach (var sub in SafeDirs(dir))
                    {
                        string sn = System.IO.Path.GetFileName(sub);
                        int sm = me.Match(sn);
                        if (sm > 0 && !Conflicts(sub, sn)) Add(found, LeftoverKind.Folder, sub, sm, "Name match under publisher folder");
                    }
            }
        }

        // ---- files: Store app data
        if (app.IsStore && app.PackageFamilyName.Length > 0 && local.Length > 0)
        {
            string pkg = System.IO.Path.Combine(local, "Packages", app.PackageFamilyName);
            if (Directory.Exists(pkg)) Add(found, LeftoverKind.Folder, pkg, 3, "Store app data");
        }

        // ---- files: shortcuts (Start menu, desktop)
        ct.ThrowIfCancellationRequested();
        ScanShortcuts(found, me, trustLocation, new[]
        {
            (F(Environment.SpecialFolder.Programs), false), (F(Environment.SpecialFolder.CommonPrograms), false),
            (F(Environment.SpecialFolder.DesktopDirectory), true), (F(Environment.SpecialFolder.CommonDesktopDirectory), true),
        });

        // ---- registry: Software\<Name>, Software\<Publisher>\<Name>
        ct.ThrowIfCancellationRequested();
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            if (view == RegistryView.Registry32 && !Environment.Is64BitOperatingSystem) continue;
            using var baseKey = OpenBase(hive, view);
            using var sw = baseKey?.OpenSubKey("SOFTWARE");
            if (sw == null) continue;
            foreach (var name in SafeSubKeys(sw))
            {
                if (SystemKeys.Contains(name)) continue; // never descend into Windows' own trees
                int m = me.Match(name);
                if (m > 0 && !Conflicts(null, name)) { AddKey(found, hive, view, @"SOFTWARE\" + name, m, "Name match"); continue; }
                if (me.IsPublisher(name) && me.Rest.Count > 0)
                {
                    using var pub = Try(() => sw.OpenSubKey(name));
                    if (pub == null) continue;
                    foreach (var sub in SafeSubKeys(pub))
                    {
                        int sm = me.Match(sub);
                        if (sm > 0 && !Conflicts(null, sub)) AddKey(found, hive, view, @"SOFTWARE\" + name + "\\" + sub, sm, "Name match under publisher key");
                    }
                }
            }
        }

        // ---- registry: things that point into the install folder (only when we trust that folder)
        if (trustLocation)
        {
            ct.ThrowIfCancellationRequested();
            ScanRunValues(found, me, true);
            ScanAppPaths(found, me);
            ScanClsids(found, me, ct);
        }
        else ScanRunValues(found, me, false); // missing-target + name match still works without a folder

        // ---- the Uninstall entry itself (forced removal)
        if (includeUninstallEntry && !app.IsStore && AppRegistry.StillInstalled(app))
        {
            var view = app.Hive == RegistryHive.CurrentUser ? RegistryView.Default : app.View;
            AddKey(found, app.Hive, view, AppRegistry.UninstallKey + "\\" + app.KeyName, 3, "Uninstall entry");
        }

        // nested items are covered by their parent
        var result = new List<Leftover>();
        foreach (var l in found.OrderBy(l => l.Kind == LeftoverKind.RegistryValue).ThenBy(l => l.Path.Length))
        {
            bool covered = result.Any(p =>
                (p.Kind == LeftoverKind.Folder && !l.IsRegistry && IsUnder(l.Path, p.Path)) ||
                (p.Kind == LeftoverKind.RegistryKey && l.IsRegistry && p.Wow32 == l.Wow32 && IsUnder(l.Path, p.Path)));
            if (!covered) result.Add(l);
        }

        // sizes of file system items
        foreach (var l in result)
        {
            ct.ThrowIfCancellationRequested();
            if (l.Kind == LeftoverKind.File) try { l.Bytes = new FileInfo(l.Path).Length; } catch { }
            else if (l.Kind == LeftoverKind.Folder) l.Bytes = FolderSize(l.Path, ct);
        }
        foreach (var l in result) l.Selected = l.Confidence >= 2;
        return result.OrderBy(l => l.IsRegistry).ThenByDescending(l => l.Confidence).ThenBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static bool SameApp(InstalledApp a, InstalledApp b) =>
        ReferenceEquals(a, b) || (a.KeyName == b.KeyName && a.Hive == b.Hive && a.View == b.View && a.Kind == b.Kind);

    // ------------------------------------------------------------------ shortcuts
    static void ScanShortcuts(List<Leftover> found, Id me, bool trustLocation, (string Root, bool Desktop)[] roots)
    {
        foreach (var (root, desktop) in roots.Where(r => r.Root.Length > 0 && Directory.Exists(r.Root)))
        {
            var leftoverLinks = new List<(string Path, int Conf, string Why)>();
            IEnumerable<string> links;
            try { links = Directory.EnumerateFiles(root, "*.lnk", desktop ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories).ToList(); }
            catch { continue; }
            foreach (var lnk in links)
            {
                string target = ShellLink.Target(lnk);
                string name = System.IO.Path.GetFileNameWithoutExtension(lnk);
                if (target.Length > 0 && trustLocation && me.Owns(target)) leftoverLinks.Add((lnk, 3, "Shortcut into install folder"));
                else if (target.Length > 0 && !File.Exists(target) && !Directory.Exists(target) &&
                         (me.Match(name) > 0 || (!desktop && me.Match(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(lnk) ?? "")) > 0)))
                    leftoverLinks.Add((lnk, 2, "Shortcut to a missing file"));
            }
            if (leftoverLinks.Count == 0) continue;

            // a Start menu folder whose shortcuts are all leftovers goes as a whole
            var byDir = leftoverLinks.GroupBy(l => System.IO.Path.GetDirectoryName(l.Path) ?? "", StringComparer.OrdinalIgnoreCase);
            foreach (var g in byDir)
            {
                bool whole = !desktop && !g.Key.Equals(root, StringComparison.OrdinalIgnoreCase) && FolderHoldsOnly(g.Key, g.Select(l => l.Path));
                if (whole) Add(found, LeftoverKind.Folder, g.Key, g.Min(l => l.Conf), "Start menu folder");
                else foreach (var l in g) Add(found, LeftoverKind.File, l.Path, l.Conf, l.Why);
            }
        }
    }

    static bool FolderHoldsOnly(string dir, IEnumerable<string> files)
    {
        try
        {
            var set = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            if (Directory.EnumerateDirectories(dir).Any()) return false;
            return Directory.EnumerateFiles(dir).All(f => set.Contains(f) || System.IO.Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ registry pointers
    static void ScanRunValues(List<Leftover> found, Id me, bool trustLocation)
    {
        const string run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            using var b = OpenBase(hive, view);
            using var k = Try(() => b?.OpenSubKey(run));
            if (k == null) continue;
            foreach (var v in k.GetValueNames())
            {
                if (k.GetValue(v) is not string cmd) continue;
                string exe = LocationFinder.ExePath(cmd);
                if (exe.Length == 0) continue;
                if (trustLocation && me.Owns(CommandPath(cmd)))
                    found.Add(new Leftover { Kind = LeftoverKind.RegistryValue, Path = KeyPath(hive, run), ValueName = v, Wow32 = view == RegistryView.Registry32, Confidence = 3, Reason = "Startup entry into install folder" });
                else if (!File.Exists(exe) && me.Match(v) > 0)
                    found.Add(new Leftover { Kind = LeftoverKind.RegistryValue, Path = KeyPath(hive, run), ValueName = v, Wow32 = view == RegistryView.Registry32, Confidence = 2, Reason = "Startup entry to a missing file" });
            }
        }
    }

    static void ScanAppPaths(List<Leftover> found, Id me)
    {
        const string ap = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            using var b = OpenBase(hive, view);
            using var k = Try(() => b?.OpenSubKey(ap));
            if (k == null) continue;
            foreach (var sub in SafeSubKeys(k))
            {
                using var s = Try(() => k.OpenSubKey(sub));
                if (s?.GetValue("") is string exe && me.Owns(CommandPath(exe)))
                    AddKey(found, hive, view, ap + "\\" + sub, 3, "App path into install folder");
            }
        }
    }

    /// <summary>COM classes whose server lives in the install folder: once the files are gone they only break Explorer menus.</summary>
    static void ScanClsids(List<Leftover> found, Id me, CancellationToken ct)
    {
        foreach (var (hive, view, path) in new[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Classes\CLSID"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes\CLSID"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Classes\CLSID"),
        })
        {
            using var b = OpenBase(hive, view);
            using var k = Try(() => b?.OpenSubKey(path));
            if (k == null) continue;
            foreach (var clsid in SafeSubKeys(k))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var server in new[] { "InprocServer32", "LocalServer32" })
                {
                    using var s = Try(() => k.OpenSubKey(clsid + "\\" + server));
                    if (s?.GetValue("") is not string cmd) continue;
                    if (me.Owns(CommandPath(cmd))) { AddKey(found, hive, view, path + "\\" + clsid, 3, "COM class from install folder"); break; }
                }
            }
        }
    }

    // ------------------------------------------------------------------ helpers
    static void Add(List<Leftover> list, LeftoverKind kind, string path, int conf, string why)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (kind == LeftoverKind.Folder && !LocationFinder.IsSpecificFolder(path)) return;
        if (IsOwnData(path)) return;
        if (list.Any(l => !l.IsRegistry && l.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        list.Add(new Leftover { Kind = kind, Path = path, Confidence = conf, Reason = why });
    }

    static void AddKey(List<Leftover> list, RegistryHive hive, RegistryView view, string sub, int conf, string why)
    {
        string p = KeyPath(hive, sub);
        bool wow = view == RegistryView.Registry32;
        if (list.Any(l => l.Kind == LeftoverKind.RegistryKey && l.Wow32 == wow && l.Path.Equals(p, StringComparison.OrdinalIgnoreCase))) return;
        list.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = p, Wow32 = wow, Confidence = conf, Reason = why });
    }

    /// <summary>Path part of a command line for a prefix test: env vars expanded, leading quote dropped, cut at the closing quote.</summary>
    static string CommandPath(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd ?? "").Trim();
        if (cmd.StartsWith('"')) { int e = cmd.IndexOf('"', 1); cmd = e > 0 ? cmd[1..e] : cmd.Trim('"'); }
        return cmd;
    }

    public static string KeyPath(RegistryHive hive, string sub) =>
        (hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER\\" : "HKEY_LOCAL_MACHINE\\") + sub;

    /// <summary>Max Scanning's own settings and quarantine are never leftovers of anything.</summary>
    static bool IsOwnData(string path)
    {
        string own = System.IO.Path.GetDirectoryName(Quarantine.Root) ?? "";
        return (own.Length > 0 && (IsUnder(path, own) || IsUnder(own, path))) || IsUnder(AppContext.BaseDirectory.TrimEnd('\\'), path);
    }

    static RegistryKey OpenBase(RegistryHive hive, RegistryView view)
    {
        try { return RegistryKey.OpenBaseKey(hive, view); } catch { return null; }
    }

    static T Try<T>(Func<T> f) where T : class { try { return f(); } catch { return null; } }

    static string[] SafeSubKeys(RegistryKey k) { try { return k.GetSubKeyNames(); } catch { return Array.Empty<string>(); } }

    static IEnumerable<string> SafeDirs(string dir)
    {
        try
        {
            return Directory.EnumerateDirectories(dir).Where(d =>
            {
                try { return (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0; } catch { return false; }
            }).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    static long FolderSize(string dir, CancellationToken ct)
    {
        try
        {
            var t = MaxScanning.Scan.DirScanner.ScanSub(dir, new MaxScanning.Scan.ScanOptions { PreferMft = false, Threads = 8 }, ct);
            return t.Root >= 0 ? t.Size[t.Root] : 0;
        }
        catch (OperationCanceledException) { throw; }
        catch { return 0; }
    }

    public static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
        path = path.TrimEnd('\\'); root = root.TrimEnd('\\');
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
               (path.Length > root.Length && path[root.Length] == '\\' && path.StartsWith(root, StringComparison.OrdinalIgnoreCase));
    }
}
