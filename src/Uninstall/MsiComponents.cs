using System.Security.Principal;
using Microsoft.Win32;

namespace MaxScanning.Uninstall;

/// <summary>
/// Install folder of Windows Installer products that do not record one. Windows Installer keeps, for every component,
/// the key path it installed and which products use it (Installer\UserData\&lt;SID&gt;\Components). The folder most of a
/// product's files live in is its install folder.
/// </summary>
public static class MsiComponents
{
    const string UserData = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData";

    /// <summary>Product code {GUID} → file key paths, for the requested products only (one pass over all components).</summary>
    public static Dictionary<string, List<string>> FilesOf(IEnumerable<string> productCodes)
    {
        var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // squished → product code
        foreach (var pc in productCodes) { string sq = Squish(pc); if (sq != null) want[sq] = pc; }
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (want.Count == 0) return result;

        var sids = new List<string> { "S-1-5-18" };
        try { var sid = WindowsIdentity.GetCurrent().User?.Value; if (sid != null) sids.Add(sid); } catch { }
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            foreach (var sid in sids)
            {
                using var comps = hklm.OpenSubKey(UserData + "\\" + sid + "\\Components");
                if (comps == null) continue;
                foreach (var c in comps.GetSubKeyNames())
                {
                    try
                    {
                        using var k = comps.OpenSubKey(c);
                        if (k == null) continue;
                        foreach (var v in k.GetValueNames())
                        {
                            if (!want.TryGetValue(v, out var pc)) continue;
                            if (k.GetValue(v) is not string path || !LooksLikeFile(path)) continue;
                            if (!result.TryGetValue(pc, out var list)) result[pc] = list = new List<string>();
                            list.Add(path.Replace('?', ':'));
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return result;
    }

    /// <summary>Key paths are files ("C:\..."), folders ("C:\...\"), or registry ("02:\SOFTWARE\..."): keep file system ones.</summary>
    static bool LooksLikeFile(string p) =>
        p.Length > 3 && char.IsLetter(p[0]) && (p[1] == ':' || p[1] == '?') && p[2] == '\\';

    /// <summary>The packed GUID form Windows Installer uses as registry key and value names.</summary>
    public static string Squish(string guid)
    {
        string g = (guid ?? "").Trim('{', '}').Replace("-", "");
        if (g.Length != 32) return null;
        var c = new char[32];
        for (int i = 0; i < 8; i++) c[i] = g[7 - i];
        for (int i = 0; i < 4; i++) c[8 + i] = g[11 - i];
        for (int i = 0; i < 4; i++) c[12 + i] = g[15 - i];
        for (int i = 16; i < 32; i += 2) { c[i] = g[i + 1]; c[i + 1] = g[i]; }
        return new string(c).ToUpperInvariant();
    }

    /// <summary>
    /// Pick the folder that holds most of the files: group by the first folder under a search root, take the biggest
    /// group, then the deepest folder all of that group's files share.
    /// </summary>
    public static (string Folder, int Files) PickFolder(List<string> files, IReadOnlyList<string> searchRoots)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            string dir = f.EndsWith('\\') ? f.TrimEnd('\\') : Path.GetDirectoryName(f) ?? "";
            foreach (var r in searchRoots)
            {
                if (dir.Length <= r.Length + 1 || !dir.StartsWith(r, StringComparison.OrdinalIgnoreCase) || dir[r.Length] != '\\') continue;
                int end = dir.IndexOf('\\', r.Length + 1);
                string top = end < 0 ? dir : dir[..end];
                if (!groups.TryGetValue(top, out var l)) groups[top] = l = new List<string>();
                l.Add(dir);
                break;
            }
        }
        if (groups.Count == 0) return (null, 0);
        var best = groups.OrderByDescending(g => g.Value.Count).First();
        string common = best.Value[0];
        foreach (var d in best.Value)
            while (!(d.Equals(common, StringComparison.OrdinalIgnoreCase) || d.StartsWith(common + "\\", StringComparison.OrdinalIgnoreCase)))
                common = Path.GetDirectoryName(common) ?? best.Key;
        if (common.Length < best.Key.Length) common = best.Key;
        return (common, best.Value.Count);
    }
}
