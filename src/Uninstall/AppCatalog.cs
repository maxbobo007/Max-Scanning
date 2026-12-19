namespace MaxScanning.Uninstall;

/// <summary>
/// Shared, lazily loaded list of installed programs. The treemap's context menu asks it "does this folder belong to a
/// program?" without ever blocking the UI: until the background load finishes the answer is simply "no".
/// </summary>
public static class AppCatalog
{
    static volatile List<InstalledApp> _apps;
    static Task _loading;
    static DateTime _loadedAt;
    static readonly object _lock = new();

    public static IReadOnlyList<InstalledApp> Current => _apps;
    public static event Action Changed;

    /// <summary>Start a background load if nothing is loaded or the list is older than a few minutes.</summary>
    public static void Warm()
    {
        lock (_lock)
        {
            if (_loading is { IsCompleted: false }) return;
            if (_apps != null && DateTime.UtcNow - _loadedAt < TimeSpan.FromMinutes(5)) return;
            _loading = Task.Run(() => { try { Set(AppRegistry.Enumerate()); } catch { } });
        }
    }

    public static void Set(List<InstalledApp> apps)
    {
        _apps = apps;
        _loadedAt = DateTime.UtcNow;
        Changed?.Invoke();
    }

    public static void Remove(InstalledApp app)
    {
        var cur = _apps;
        if (cur == null) return;
        var copy = new List<InstalledApp>(cur);
        if (copy.Remove(app)) { _apps = copy; Changed?.Invoke(); }
    }

    /// <summary>The program whose install folder is <paramref name="path"/> or contains it (deepest folder wins).</summary>
    public static InstalledApp FindByFolder(string path)
    {
        var apps = _apps;
        if (apps == null || string.IsNullOrEmpty(path)) return null;
        string p = path.TrimEnd('\\');
        InstalledApp best = null;
        foreach (var a in apps)
        {
            if (!a.HasLocation) continue;
            string loc = a.Location.TrimEnd('\\');
            bool hit = p.Equals(loc, StringComparison.OrdinalIgnoreCase) ||
                       (p.Length > loc.Length && p[loc.Length] == '\\' && p.StartsWith(loc, StringComparison.OrdinalIgnoreCase));
            if (!hit) continue;
            if (best == null || loc.Length > best.Location.TrimEnd('\\').Length ||
                (loc.Length == best.Location.TrimEnd('\\').Length && Rank(a) > Rank(best))) best = a;
        }
        return best;
    }

    static int Rank(InstalledApp a) => (a.SharedLocation ? 0 : 10) + (int)(5 - a.LocationSource);
}
