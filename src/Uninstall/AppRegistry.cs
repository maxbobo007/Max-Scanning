using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MaxScanning.Uninstall;

/// <summary>Reads the installed-programs list from the Uninstall registry keys (HKLM 64/32-bit and HKCU).</summary>
public static class AppRegistry
{
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    public const string UninstallKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    static readonly Regex Guid = new(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$", RegexOptions.Compiled);
    static readonly Regex KbKey = new(@"^KB\d{6,}", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly HashSet<string> UpdateReleaseTypes = new(StringComparer.OrdinalIgnoreCase)
        { "Update", "Hotfix", "Security Update", "Update Rollup", "ServicePack", "Service Pack" };

    /// <summary>Enumerate installed programs, skipping system components and updates, then resolve install folders.</summary>
    public static List<InstalledApp> Enumerate(bool resolveLocations = true, bool includeStore = true)
    {
        var store = includeStore ? Task.Run(StoreApps.Enumerate) : null; // PowerShell start-up runs alongside the registry pass
        var views = new List<(RegistryHive, RegistryView)> { (RegistryHive.LocalMachine, RegistryView.Registry64) };
        if (Environment.Is64BitOperatingSystem) views.Add((RegistryHive.LocalMachine, RegistryView.Registry32));
        views.Add((RegistryHive.CurrentUser, RegistryView.Default)); // HKCU\Software is not redirected

        var all = new List<InstalledApp>();
        foreach (var (hive, view) in views)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(UninstallKey);
                if (un == null) continue;
                foreach (var name in un.GetSubKeyNames())
                {
                    try
                    {
                        using var k = un.OpenSubKey(name);
                        var app = k == null ? null : Read(k, name, hive, view);
                        if (app != null) all.Add(app);
                    }
                    catch { /* unreadable key: skip */ }
                }
            }
            catch { /* hive unavailable */ }
        }

        var list = Dedupe(all);
        if (resolveLocations) LocationFinder.ResolveAll(list);
        if (store != null) try { list.AddRange(store.Result); } catch { }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    static InstalledApp Read(RegistryKey k, string keyName, RegistryHive hive, RegistryView view)
    {
        string S(string v) => (k.GetValue(v) as string ?? "").Trim();
        long N(string v) => k.GetValue(v) switch { int i => (uint)i, long l => l, string s when long.TryParse(s, out long x) => x, _ => 0 };

        string name = S("DisplayName");
        if (name.Length == 0) return null;
        if (N("SystemComponent") == 1) return null;
        if (S("ParentKeyName").Length > 0) return null;                  // child of another product (patch, language pack)
        if (UpdateReleaseTypes.Contains(S("ReleaseType"))) return null;
        if (KbKey.IsMatch(keyName)) return null;

        var app = new InstalledApp
        {
            KeyName = keyName, Hive = hive, View = view == RegistryView.Default ? RegistryView.Registry64 : view,
            Name = name, Publisher = S("Publisher"), Version = S("DisplayVersion"),
            UninstallString = S("UninstallString"), QuietUninstallString = S("QuietUninstallString"),
            InstallLocationRaw = S("InstallLocation"), DisplayIcon = S("DisplayIcon"),
            EstimatedBytes = N("EstimatedSize") * 1024,
        };
        if (hive == RegistryHive.CurrentUser) app.View = RegistryView.Registry64;

        bool guidKey = Guid.IsMatch(keyName);
        app.IsMsi = N("WindowsInstaller") == 1 || (guidKey && app.UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase));
        if (app.IsMsi && guidKey) app.ProductCode = keyName.ToUpperInvariant();

        if (DateTime.TryParseExact(S("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) app.InstallDate = d;

        if (app.UninstallString.Length == 0 && app.QuietUninstallString.Length == 0 && !app.IsMsi) return null; // nothing can remove it
        return app;
    }

    /// <summary>The same product often appears in more than one view; keep the entry with the most information.</summary>
    static List<InstalledApp> Dedupe(List<InstalledApp> all)
    {
        var best = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in all)
        {
            string id = a.Name + "\u0001" + a.Version + "\u0001" + a.Publisher;
            if (!best.TryGetValue(id, out var cur) || Score(a) > Score(cur)) best[id] = a;
        }
        return best.Values.ToList();
    }

    static int Score(InstalledApp a) =>
        (a.InstallLocationRaw.Length > 0 ? 4 : 0) + (a.UninstallString.Length > 0 ? 2 : 0) + (a.EstimatedBytes > 0 ? 1 : 0);

    /// <summary>True while the app's Uninstall key still exists (used to tell whether an uninstall went through).</summary>
    public static bool StillInstalled(InstalledApp app)
    {
        if (app.IsStore) return StoreApps.IsInstalled(app);
        try
        {
            using var root = RegistryKey.OpenBaseKey(app.Hive, app.Hive == RegistryHive.CurrentUser ? RegistryView.Default : app.View);
            using var k = root.OpenSubKey(UninstallKey + "\\" + app.KeyName);
            return k != null;
        }
        catch { return true; }
    }
}
