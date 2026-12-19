using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MaxScanning.Uninstall;

/// <summary>Steam games: "Steam App &lt;id&gt;" entries uninstall through steam.exe, so their folder comes from the app manifest.</summary>
public static class SteamLibrary
{
    static readonly Regex AppKey = new(@"^Steam App (\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex PathEntry = new(@"""path""\s+""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex InstallDir = new(@"""installdir""\s+""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex SizeOnDisk = new(@"""SizeOnDisk""\s+""(\d+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static List<string> _libraries;

    public static void Reset() => _libraries = null;

    public static string AppId(InstalledApp a)
    {
        var m = AppKey.Match(a.KeyName);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>Install folder and size of a Steam app, or null when it is not a Steam app or has no manifest.</summary>
    public static (string Folder, long Bytes)? Find(InstalledApp a)
    {
        string id = AppId(a);
        if (id == null) return null;
        foreach (var lib in Libraries())
        {
            string acf = Path.Combine(lib, "steamapps", "appmanifest_" + id + ".acf");
            if (!File.Exists(acf)) continue;
            try
            {
                string text = File.ReadAllText(acf);
                var dir = InstallDir.Match(text);
                if (!dir.Success) continue;
                string folder = Path.Combine(lib, "steamapps", "common", Unescape(dir.Groups[1].Value));
                long.TryParse(SizeOnDisk.Match(text).Groups[1].Value, out long bytes);
                if (Directory.Exists(folder)) return (folder, bytes);
            }
            catch { }
        }
        return null;
    }

    static List<string> Libraries()
    {
        if (_libraries != null) return _libraries;
        var libs = new List<string>();
        string steam = null;
        try { steam = (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string)?.Replace('/', '\\'); } catch { }
        if (string.IsNullOrEmpty(steam))
            try { steam = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Valve\Steam")?.GetValue("InstallPath") as string; } catch { }
        if (!string.IsNullOrEmpty(steam) && Directory.Exists(steam))
        {
            libs.Add(steam);
            foreach (var vdf in new[] { Path.Combine(steam, "steamapps", "libraryfolders.vdf"), Path.Combine(steam, "config", "libraryfolders.vdf") })
            {
                try
                {
                    if (!File.Exists(vdf)) continue;
                    foreach (Match m in PathEntry.Matches(File.ReadAllText(vdf)))
                    {
                        string p = Unescape(m.Groups[1].Value);
                        if (Directory.Exists(p) && !libs.Contains(p, StringComparer.OrdinalIgnoreCase)) libs.Add(p);
                    }
                }
                catch { }
            }
        }
        return _libraries = libs;
    }

    static string Unescape(string s) => s.Replace("\\\\", "\\").Replace("\\\"", "\"");
}
